using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Lets drivers knock roadside presents into the truck's path during combat.</summary>
	internal sealed class WorkshopProps : MonoBehaviour
	{
		private const float Shoulder = TestRoute.HalfWidth + 3f;
		private const float Lifetime = 15f;
		private const float ToppleTime = 0.45f;
		private static readonly Vector3 BraceCenter = new Vector3(0f, 3.12f, -2.94f);
		private static readonly Vector3 BraceSize = new Vector3(6.65f, 0.42f, 0.40f);
		private static readonly (Vector3 Center, Vector3 Size, float Lean, float Lane, float Ahead)[] Gifts =
		{
			(new Vector3(0.72f, 3.02f, 0f), new Vector3(6.5f, 3.45f, 5.45f), 12f, 15f, 8f),
			(new Vector3(0.45f, 7.05f, 0.22f), new Vector3(5.9f, 5f, 4.9f), 6f, 11f, 16f),
			(new Vector3(0.02f, 11.7f, -0.24f), new Vector3(5.8f, 4.55f, 4.6f), 10f, 16f, 24f),
			(new Vector3(-0.45f, 16.5f, 0.23f), new Vector3(5.25f, 5.35f, 4.65f), 8f, 11f, 32f),
			(new Vector3(-0.8f, 21.25f, -0.16f), new Vector3(4.9f, 4.45f, 4.2f), 10f, 16f, 40f),
			(new Vector3(-1.35f, 25.7f, 0.18f), new Vector3(4.7f, 4.75f, 4.1f), 12f, 11f, 48f),
			(new Vector3(-1.75f, 30.32f, -0.18f), new Vector3(4.35f, 4.8f, 3.95f), 15f, 16f, 56f),
			(new Vector3(-2.25f, 34.9f, 0.05f), new Vector3(3.85f, 4.75f, 3.55f), 19f, 11f, 64f),
		};

		private sealed class Stack
		{
			internal Transform Stand, Brace;
			internal readonly Rigidbody[] Boxes = new Rigidbody[Gifts.Length];
			internal readonly Vector3[] Landing = new Vector3[Gifts.Length];
			internal float Side;
			internal float Start = -1f;
			internal byte Cleared;
			internal bool Released, Slowed;
		}

		private sealed class TruckContact : MonoBehaviour
		{
			internal System.Action<Rigidbody> Hit;
			private void OnCollisionEnter(Collision collision) => Hit?.Invoke(collision.rigidbody);
		}

		private readonly List<Stack> stacks = new List<Stack>(CourseLayout.GiftStacks.Length);
		private readonly List<Material> paint = new List<Material>();
		private Mesh cube;
		private bool changed;

		internal void Build(Shader shader, int floorLayer, BossTruck truck, BossBrain brain, bool authority)
		{
			Material red = Paint(shader, new Color(0.68f, 0.05f, 0.12f));
			Material green = Paint(shader, new Color(0.06f, 0.54f, 0.3f));
			Material blue = Paint(shader, new Color(0.12f, 0.38f, 0.71f));
			Material gold = Paint(shader, new Color(1f, 0.73f, 0.22f));
			Material snow = Paint(shader, new Color(0.83f, 0.97f, 1f));
			Material wood = Paint(shader, new Color(0.22f, 0.11f, 0.065f));
			Material brace = Paint(shader, new Color(1f, 0.48f, 0.06f));
			brace.SetColor("_EmissionColor", new Color(1f, 0.48f, 0.06f) * 0.65f);
			Material[] wraps = { red, green, blue };
			Material[] ribbons = { gold, snow, gold };
			cube = UnitCube();
			int hazardLayer = LayerMask.NameToLayer("DestructibleObject");
			int contactLayers = (1 << floorLayer) | LayerMask.GetMask("Default", "Player", "Enemy");
			foreach (var (leg, local, side) in CourseLayout.GiftStacks)
			{
				var shoulder = ChasePath.OnLeg(leg, local, Shoulder * side);
				Transform stand = new GameObject("Roadside gift ramp").transform;
				stand.SetParent(transform, false);
				stand.SetPositionAndRotation(shoulder.Point, Quaternion.LookRotation(shoulder.Forward));
				var stack = new Stack { Stand = stand, Side = side };
				stacks.Add(stack);

				Cube(stand, cube, wood, new Vector3(side * 0.7f, 1.05f, 0f), new Vector3(7.4f, 0.38f, 6.8f))
					.localRotation = Quaternion.Euler(0f, 0f, side * 12f);
				foreach (float end in new[] { -2.65f, 2.65f })
				{
					Cube(stand, cube, wood, new Vector3(side * 2.6f, 0.62f, end), new Vector3(0.48f, 1.34f, 0.48f));
					Cube(stand, cube, wood, new Vector3(side * -1.4f, 0.38f, end), new Vector3(0.48f, 0.82f, 0.48f));
				}
				foreach (float edge in new[] { -2.65f, 2.65f })
				{
					float baseHeight = 1.10f + edge * 0.21f;
					Cube(stand, cube, wood, new Vector3(edge * side, (baseHeight + BraceCenter.y) * 0.5f, BraceCenter.z),
						new Vector3(0.35f, BraceCenter.y - baseHeight, 0.4f));
				}
				stack.Brace = Cube(stand, cube, brace, BraceCenter, BraceSize);
				for (int i = 0; i < Gifts.Length; i++)
				{
					var (center, size, lean, lane, ahead) = Gifts[i];
					Transform gift = Cube(stand, cube, wraps[i % wraps.Length], Mirror(center, side), size);
					gift.localRotation = Quaternion.Euler(0f, 0f, lean * side);
					// The bands follow the physical box.
					Material ribbon = ribbons[i % ribbons.Length];
					Cube(gift, cube, ribbon, Vector3.zero, new Vector3(0.16f, 1.025f, 1.025f));
					Cube(gift, cube, ribbon, Vector3.zero, new Vector3(1.025f, 1.025f, 0.16f));
					if (hazardLayer >= 0)
					{
						gift.gameObject.layer = hazardLayer;
					}
					BoxCollider solid = gift.gameObject.AddComponent<BoxCollider>();
					solid.includeLayers = contactLayers;
					Rigidbody body = gift.gameObject.AddComponent<Rigidbody>();
					body.isKinematic = true;
					body.detectCollisions = false;
					body.mass = size.x * size.y * size.z * 0.8f;
					body.linearDamping = 0.6f;
					body.angularDamping = 0.85f;
					stack.Boxes[i] = body;
					stack.Landing[i] = stand.InverseTransformPoint(ChasePath.OnLeg(leg, local + ahead, lane * side).Point)
						+ Vector3.up * (Mathf.Max(size.x, size.y) * 0.5f + 0.6f);
					if (authority)
					{
						int piece = i;
						gift.gameObject.AddComponent<TruckContact>().Hit = other =>
						{
							if (truck.OwnsBody(other) && Clear(stack, piece))
							{
								changed = true;
								if (!stack.Slowed && brain.StunFromDebris())
								{
									stack.Slowed = true;
									Mod.Info("Workshop truck struck gift debris.");
								}
							}
						};
					}
				}
			}
		}

		internal int Aim(Ray ray, ref float reach)
		{
			int target = -1;
			for (int i = 0; i < stacks.Count; i++)
			{
				Stack stack = stacks[i];
				if (stack.Start >= 0f)
				{
					continue;
				}
				bool hit = ClipToPart(ray, stack.Brace, 1f, ref reach);
				foreach (Rigidbody box in stack.Boxes)
				{
					// Include the ribbon overhang in the visible box's hit area.
					hit |= ClipToPart(ray, box.transform, 1.025f, ref reach);
				}
				if (hit)
				{
					target = i;
				}
			}
			return target;
		}

		private static bool ClipToPart(Ray ray, Transform part, float padding, ref float reach)
		{
			Quaternion inverse = Quaternion.Inverse(part.rotation);
			// Rotate the ray without scaling it so the result stays in world units for gun hit ordering.
			Ray local = new Ray(inverse * (ray.origin - part.position), inverse * ray.direction);
			if (!new Bounds(Vector3.zero, part.lossyScale * padding).IntersectRay(local, out float distance) || distance >= reach)
			{
				return false;
			}
			reach = distance;
			return true;
		}

		internal void Break(int target, float clock)
		{
			if (target < 0 || target >= stacks.Count || stacks[target].Start >= 0f)
			{
				return;
			}
			Start(stacks[target], clock);
			changed = true;
		}

		internal bool TakeChanged()
		{
			bool result = changed;
			changed = false;
			return result;
		}

		internal GiftSpill[] Capture()
		{
			var spills = new List<GiftSpill>();
			for (int i = 0; i < stacks.Count; i++)
			{
				Stack stack = stacks[i];
				if (stack.Start >= 0f)
				{
					spills.Add(new GiftSpill((byte)i, stack.Start, stack.Cleared));
				}
			}
			return spills.ToArray();
		}

		internal void Follow(GiftSpill[] spills)
		{
			foreach (GiftSpill spill in spills)
			{
				Stack stack = stacks[spill.Index];
				if (stack.Start < 0f)
				{
					Start(stack, spill.Start);
				}
				for (int i = 0; i < Gifts.Length; i++)
				{
					if ((spill.Cleared & (1 << i)) != 0)
					{
						Clear(stack, i);
					}
				}
			}
		}

		private static void Start(Stack stack, float clock)
		{
			stack.Start = clock;
			stack.Brace.gameObject.SetActive(false);
		}

		private static bool Clear(Stack stack, int piece)
		{
			int bit = 1 << piece;
			if ((stack.Cleared & bit) != 0)
			{
				return false;
			}
			stack.Cleared |= (byte)bit;
			stack.Boxes[piece].detectCollisions = false;
			stack.Boxes[piece].gameObject.SetActive(false);
			return true;
		}

		internal void Tick(float clock)
		{
			foreach (Stack stack in stacks)
			{
				if (stack.Start < 0f)
				{
					continue;
				}
				float age = clock - stack.Start;
				if (age >= Lifetime)
				{
					for (int i = 0; i < Gifts.Length; i++)
					{
						Clear(stack, i);
					}
				}
				else if (!stack.Released)
				{
					Topple(stack, age);
				}
			}
		}

		/// <summary>The ramp gives boxes a readable fall onto one side of the road before the car physics takes over.</summary>
		private static void Topple(Stack stack, float age)
		{
			float t = Mathf.Clamp01(age / ToppleTime);
			float slide = t * t * (3f - 2f * t);
			for (int i = 0; i < Gifts.Length; i++)
			{
				if ((stack.Cleared & (1 << i)) != 0)
				{
					continue;
				}
				Rigidbody box = stack.Boxes[i];
				var (center, _, lean, _, _) = Gifts[i];
				box.transform.localPosition = Vector3.LerpUnclamped(Mirror(center, stack.Side), stack.Landing[i], slide) +
					Vector3.up * (5f * t * (1f - t));
				box.transform.localRotation = Quaternion.Euler(0f, i * 20f * t, stack.Side * Mathf.Lerp(lean, 95f, slide));
				if (t >= 1f)
				{
					// Assign the pose to the body before enabling contacts, even with automatic transform syncing off.
					box.position = box.transform.position;
					box.rotation = box.transform.rotation;
					box.isKinematic = false;
					box.detectCollisions = true;
					box.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
					box.interpolation = RigidbodyInterpolation.Interpolate;
					box.linearVelocity = stack.Stand.TransformDirection(new Vector3(-stack.Side * 2.2f, -1.4f, 2f));
					box.angularVelocity = stack.Stand.forward * (stack.Side * 2.2f);
				}
			}
			stack.Released = t >= 1f;
		}

		private static Vector3 Mirror(Vector3 point, float side) => new Vector3(point.x * side, point.y, point.z);

		internal static Transform Cube(Transform parent, Mesh mesh, Material material, Vector3 center, Vector3 size)
		{
			GameObject box = new GameObject("Gift");
			box.transform.SetParent(parent, false);
			box.transform.localPosition = center;
			box.transform.localScale = size;
			box.AddComponent<MeshFilter>().sharedMesh = mesh;
			box.AddComponent<MeshRenderer>().sharedMaterial = material;
			return box.transform;
		}

		internal static Mesh UnitCube()
		{
			var surface = new TestRoute.Surface();
			foreach (Vector3 normal in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back })
			{
				Vector3 a = (normal.y == 0f ? Vector3.up : Vector3.right) * 0.5f;
				Vector3 b = Vector3.Cross(normal, a);
				Vector3 center = normal * 0.5f;
				surface.Quad(center - a - b, center - a + b, center + a - b, center + a + b);
			}
			var mesh = new Mesh { name = "Workshop gift cube" };
			mesh.SetVertices(surface.Vertices);
			mesh.SetTriangles(surface.Triangles, 0);
			mesh.RecalculateNormals();
			return mesh;
		}

		private Material Paint(Shader shader, Color color)
		{
			Material material = new Material(shader) { color = color };
			material.SetFloat("_Smoothness", 0f);
			material.EnableKeyword("_EMISSION");
			material.SetColor("_EmissionColor", color * 0.17f);
			paint.Add(material);
			return material;
		}

		private void OnDestroy()
		{
			Object.Destroy(cube);
			foreach (Material material in paint)
			{
				Object.Destroy(material);
			}
		}
	}
}
