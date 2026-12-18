using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// The roof Yeti's ice magic (owner, 2026-12-05): a frost bolt thrown at a lane (a car caught gets a frosted view and the ice grip)
	/// and breakaway ice walls that slow cars without a rigid-body impact.
	/// Each machine shows them from the host's attack cue and settles them for its own cars, as the snow cloud and ice slick are.
	/// </summary>
	internal sealed class RoofMagic : MonoBehaviour
	{
		internal const float BoltFlight = 0.65f;
		internal const float BoltWidth = 12f, BoltDepth = 38f;
		private const float BoltSize = 2.2f;
		private const float FrostSeconds = 3f;
		/// <summary>A wall block: most of a lane wide, a car's roof high and a car's width deep (game units).</summary>
		internal const float BlockWidth = 10.5f, BlockDepth = 4.5f;
		private const float BlockHeight = 9f;
		private const float WallRise = 0.25f, WallLife = 6f, WallSink = 0.5f;

		private readonly List<Object> assets = new List<Object>();
		private readonly List<Block> blocks = new List<Block>(4);
		private readonly Stack<Block> spareBlocks = new Stack<Block>(4);
		private readonly HashSet<Rigidbody> slowedThisStep = new HashSet<Rigidbody>();
		internal int ActiveWalls
		{
			get
			{
				int count = 0;
				foreach (Block block in blocks)
				{
					if (!block.Broken) count++;
				}
				return count;
			}
		}
		private ChaseEffects effects;
		private ChasePath path;
		private Transform bolt;
		private Vector3 boltFrom, boltTo, boltForward;
		private float boltAge = -1f;
		internal bool BoltInFlight => boltAge >= 0f;
		private Mesh slab;
		private Material ice;

		private sealed class Block
		{
			internal Transform Shape;
			internal Vector3 Center;
			internal float Distance, Lane, Age;
			internal bool Broken;
		}

		internal void Build(Shader shader, ChaseEffects chaseEffects, ChasePath route)
		{
			effects = chaseEffects;
			path = route;
			ice = effects.Paint(shader, new Color(0.62f, 0.86f, 0.98f), 0.35f);
			Material glow = effects.Paint(shader, new Color(0.55f, 0.92f, 1f), 2.2f);
			slab = IceBlock(Vector3.one);
			assets.Add(slab);
			bolt = Shape("Frost bolt", slab, glow);
			bolt.localScale = Vector3.one * BoltSize;
			bolt.gameObject.SetActive(false);
			// Two casts can overlap, each with up to two lane blocks.
			for (int i = 0; i < 4; i++) spareBlocks.Push(CreateBlock());
		}

		/// <summary>The bolt flies to the marked lane, where the driver's position is checked on impact.</summary>
		internal void Bolt(Vector3 from, float distance, float lane)
		{
			boltFrom = from;
			var target = path.Sample(distance, lane);
			boltTo = target.Point + Vector3.up * 2f;
			boltForward = target.Forward;
			boltAge = 0f;
			bolt.position = from;
			bolt.gameObject.SetActive(true);
		}

		/// <summary>Ice walls rise across <paramref name="lanes"/> at <paramref name="distance"/> along the road.</summary>
		internal void Wall(float distance, IReadOnlyList<float> lanes)
		{
			foreach (float lane in lanes)
			{
				var at = path.Sample(distance, lane);
				Block block = spareBlocks.Count > 0 ? spareBlocks.Pop() : CreateBlock();
				block.Center = at.Point;
				block.Distance = distance;
				block.Lane = lane;
				block.Age = 0f;
				block.Broken = false;
				block.Shape.localScale = new Vector3(BlockWidth, 0.01f, BlockDepth);
				block.Shape.SetPositionAndRotation(at.Point, Quaternion.LookRotation(at.Forward));
				block.Shape.gameObject.SetActive(true);
				blocks.Add(block);
			}
		}

		private Block CreateBlock()
		{
			Transform shape = Shape("Ice wall", slab, ice);
			shape.gameObject.SetActive(false);
			return new Block { Shape = shape };
		}

		private void Recycle(Block block)
		{
			block.Shape.gameObject.SetActive(false);
			spareBlocks.Push(block);
		}

		/// <summary>Is a stretch of a lane blocked by a standing wall? (The AI steer round it as round a marked lane.)</summary>
		internal bool Blocks(float start, float end, float lane)
		{
			foreach (Block block in blocks)
			{
				if (!block.Broken && block.Distance >= start - BlockDepth && block.Distance <= end + BlockDepth &&
					Mathf.Abs(block.Lane - lane) <= BlockWidth * 0.5f + 3.9f)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Moves the bolt and walls; cars driven on this machine that meet a wall shatter it.</summary>
		internal void Tick(float dt, CarControllerNew player, CarLink link, IReadOnlyList<EnemyController> allies)
		{
			slowedThisStep.Clear();
			if (BoltInFlight)
			{
				boltAge += dt;
				float s = Mathf.Clamp01(boltAge / BoltFlight);
				bolt.position = Vector3.Lerp(boltFrom, boltTo, s) + Vector3.up * (4f * s * (1f - s) * 3f);
				bolt.Rotate(400f * dt, 650f * dt, 0f, Space.Self);
				if (s >= 1f)
				{
					boltAge = -1f;
					bolt.gameObject.SetActive(false);
					effects.IcePound(boltTo);
					if (player != null && link != null && link.hp > 0f && player.rb != null && !player.rb.isKinematic)
					{
						Vector3 driver = player.rb.worldCenterOfMass;
						Vector3 offset = driver - boltTo;
						Vector3 right = Vector3.Cross(Vector3.up, boltForward);
						if (Mathf.Abs(Vector3.Dot(offset, boltForward)) <= BoltDepth * 0.5f &&
							Mathf.Abs(Vector3.Dot(offset, right)) <= BoltWidth * 0.5f && Mathf.Abs(offset.y) <= 4f)
						{
							effects.FrostHit(driver, FrostSeconds);
							TextController.EnqueueRandomText(0.7f, "FROZEN!");
						}
					}
				}
			}
			for (int i = blocks.Count - 1; i >= 0; i--)
			{
				Block block = blocks[i];
				block.Age += dt;
				if (block.Age >= WallLife + WallSink)
				{
					Recycle(block);
					blocks.RemoveAt(i);
					continue;
				}
				if (block.Broken)
				{
					continue;
				}
				float rise = Mathf.Clamp01(block.Age / WallRise) * (1f - Mathf.Clamp01((block.Age - WallLife) / WallSink));
				float height = Mathf.Max(0.01f, BlockHeight * rise);
				if (block.Shape.localScale.y != height)
				{
					block.Shape.localScale = new Vector3(BlockWidth, height, BlockDepth);
				}
				if (rise < 0.5f) continue;
				if (link != null && link.hp > 0f && HitsWall(block, player, height, dt, 1f))
				{
					ShatterWall(block, player.rb);
					continue;
				}
				if (allies == null) continue;
				foreach (EnemyController ally in allies)
				{
					if (ally != null && ally.alive && HitsWall(block, ally.carController, height, dt, 1.5f))
					{
						ShatterWall(block, ally.carController.rb);
						break;
					}
				}
			}
		}

		private static bool HitsWall(Block block, CarControllerNew car, float height, float dt, float scale)
		{
			if (car == null || car.rb == null || car.rb.isKinematic) return false;
			Vector3 offset = car.rb.worldCenterOfMass - block.Center;
			if (offset.y < -2f || offset.y > height + 2f) return false;
			Vector3 forward = Vector3.ProjectOnPlane(car.transform.forward, Vector3.up).normalized;
			Vector3 wallForward = block.Shape.forward, speed = car.rb.linearVelocity;
			return forward.sqrMagnitude > 0.5f && BarrelRules.Sweeps(offset.x, offset.z, forward.x, forward.z,
				4.5f * scale, 2.6f * scale, speed.x, speed.z, dt, 0f, 0f, 0f, wallForward.x, wallForward.z,
				BlockDepth * 0.5f, BlockWidth * 0.5f);
		}

		private void ShatterWall(Block block, Rigidbody body)
		{
			if (slowedThisStep.Add(body))
			{
				Vector3 velocity = body.linearVelocity;
				body.linearVelocity = new Vector3(velocity.x * 0.6f, velocity.y, velocity.z * 0.6f);
			}
			block.Broken = true;
			block.Age = WallLife + WallSink;
			block.Shape.gameObject.SetActive(false);
			effects.Shatter(block.Center + Vector3.up * (BlockHeight * 0.5f));
		}

		internal void Clear()
		{
			boltAge = -1f;
			if (bolt != null)
			{
				bolt.gameObject.SetActive(false);
			}
			foreach (Block block in blocks)
			{
				Recycle(block);
			}
			blocks.Clear();
		}

		private Transform Shape(string name, Mesh mesh, Material material)
		{
			GameObject shape = new GameObject(name);
			shape.transform.SetParent(transform, false);
			shape.AddComponent<MeshFilter>().sharedMesh = mesh;
			MeshRenderer renderer = shape.AddComponent<MeshRenderer>();
			renderer.sharedMaterial = material;
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			return shape.transform;
		}

		/// <summary>A unit block standing on its base (y 0 to 1), so scaling its height raises it from the road.</summary>
		internal static Mesh IceBlock(Vector3 size)
		{
			Mesh mesh = new Mesh { name = "Ice block" };
			var v = new List<Vector3>();
			var t = new List<int>();
			Vector3[] c =
			{
				new Vector3(-0.5f, 0f, -0.5f), new Vector3(0.5f, 0f, -0.5f), new Vector3(0.5f, 1f, -0.5f), new Vector3(-0.5f, 1f, -0.5f),
				new Vector3(-0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, 0.5f), new Vector3(0.5f, 1f, 0.5f), new Vector3(-0.5f, 1f, 0.5f),
			};
			// Unity's front faces are clockwise seen from outside.
			int[][] faces = { new[] { 0, 3, 2, 1 }, new[] { 5, 6, 7, 4 }, new[] { 4, 7, 3, 0 }, new[] { 1, 2, 6, 5 }, new[] { 3, 7, 6, 2 }, new[] { 4, 0, 1, 5 } };
			foreach (int[] f in faces)
			{
				int start = v.Count;
				foreach (int index in f)
				{
					v.Add(Vector3.Scale(c[index], size));
				}
				t.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
			}
			mesh.SetVertices(v);
			mesh.SetTriangles(t, 0);
			mesh.RecalculateNormals();
			mesh.RecalculateBounds();
			return mesh;
		}

		private void OnDestroy()
		{
			foreach (Object asset in assets)
			{
				if (asset != null)
				{
					Object.Destroy(asset);
				}
			}
		}
	}
}
