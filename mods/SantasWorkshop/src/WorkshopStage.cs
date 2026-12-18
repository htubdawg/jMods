using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>The driver stays on the road while the Yeti steals a gift on the factory floor beside it.</summary>
	internal sealed class WorkshopStage : MonoBehaviour
	{
		private readonly List<Material> paints = new List<Material>();
		private readonly List<Transform> conveyorGifts = new List<Transform>();
		private Transform floor;
		private Transform stolenGift;
		private BossTruck truck;
		private Mesh cube, hallMesh;
		private ChasePath path;
		private bool playing, complete;

		/// <summary>The present scene is under way: the Workshop Yeti is still running for the truck.</summary>
		internal bool Playing => playing && !complete;
		private Material steel, beam, rubber, ribbon, red, green, blue;

		internal void Build(ChasePath path, BossTruck boss, Shader shader)
		{
			truck = boss;
			this.path = path;
			var road = ChasePath.OnLeg(WorkshopStageLayout.Leg, WorkshopStageLayout.Local);
			transform.SetPositionAndRotation(road.Point, Quaternion.LookRotation(road.Forward));
			cube = WorkshopProps.UnitCube();
			steel = Paint(shader, 0x24626D, 0.24f);
			beam = Paint(shader, 0x8C3036, 0.26f);
			rubber = Paint(shader, 0x283138, 0.25f);
			ribbon = Paint(shader, 0xF1C064, 0.48f);
			red = Paint(shader, 0xBA3845, 0.32f);
			green = Paint(shader, 0x4A8852, 0.38f);
			blue = Paint(shader, 0x3B7795, 0.42f);
			BuildHall(shader);
			BuildFactoryFloor();

			stolenGift = Gift("Yeti's gift", floor, red, 1.65f);
			try
			{
				truck.PoseWorkshopYeti(transform, new Vector3(34f, 0.31f, WorkshopStageLayout.ActorStart),
					Quaternion.Euler(0f, 70f, 0f), WorkshopStageLayout.Pickup, 0f);
				stolenGift.position = truck.RoofGrip;
			}
			finally
			{
				truck.HideRoofYeti();
			}

			Vector3 pickup = stolenGift.localPosition;
			float counterHeight = Mathf.Max(0.2f, pickup.y - stolenGift.localScale.y * 0.5f - 0.24f);
			Block("Dispatch counter", beam, new Vector3(pickup.x, 0.24f + counterHeight * 0.5f, pickup.z),
				new Vector3(2.8f, counterHeight, 3.7f));
			BuildDressing(shader);
		}

		private void BuildDressing(Shader shader)
		{
			VillageAssets dressing = null;
			try
			{
				dressing = VillageAssets.Create(transform, shader);
				dressing.gameObject.name = "Toy works scenery";
				foreach (var (name, mesh) in WorkshopDressingModels.Sections)
				{
					dressing.AddPacked(name, mesh);
				}
			}
			catch (Exception ex)
			{
				if (dressing != null)
				{
					Object.Destroy(dressing.gameObject);
				}
				Mod.Log.LogWarning("Could not dress the Workshop interior: " + ex.Message);
			}
		}

		/// <summary>The hall's shell from <see cref="WorkshopHall"/>: one mesh with a submesh per palette colour, colliders on the solid boxes.</summary>
		private void BuildHall(Shader shader)
		{
			List<WorkshopHall.Box> boxes = WorkshopHall.Boxes();
			int paints = WorkshopHall.Colours.Length;
			var vertices = new List<Vector3>(boxes.Count * 24);
			var normals = new List<Vector3>(boxes.Count * 24);
			var triangles = new List<int>[paints];
			for (int i = 0; i < paints; i++)
			{
				triangles[i] = new List<int>();
			}
			// Faces by corner bits (WorkshopHall.Box.Corners): -x, +x, -y, +y, -z, +z.
			int[][] faces = { new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 } };
			foreach (WorkshopHall.Box box in boxes)
			{
				var corners = box.Corners();
				Vector3 middle = new Vector3(box.X, box.Y, box.Z);
				foreach (int[] face in faces)
				{
					Vector3 a = Point(corners[face[0]]), b = Point(corners[face[1]]), c = Point(corners[face[2]]), d = Point(corners[face[3]]);
					Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
					// Unity's front faces wind clockwise seen from outside, which makes this cross product point outward.
					if (Vector3.Dot(normal, (a + c) * 0.5f - middle) < 0f)
					{
						(b, d) = (d, b);
						normal = -normal;
					}
					int start = vertices.Count;
					vertices.Add(a);
					vertices.Add(b);
					vertices.Add(c);
					vertices.Add(d);
					for (int k = 0; k < 4; k++)
					{
						normals.Add(normal);
					}
					triangles[(int)box.Paint].AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
				}
				if (box.Solid)
				{
					GameObject solid = new GameObject(box.Name);
					solid.transform.SetParent(transform, false);
					solid.transform.SetLocalPositionAndRotation(middle, Quaternion.Euler(box.Pitch, 0f, box.Roll));
					solid.AddComponent<BoxCollider>().size = new Vector3(box.W, box.H, box.D);
				}
			}

			hallMesh = new Mesh { name = "Toy works hall", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
			hallMesh.SetVertices(vertices);
			hallMesh.SetNormals(normals);
			hallMesh.subMeshCount = paints;
			var materials = new Material[paints];
			for (int i = 0; i < paints; i++)
			{
				hallMesh.SetTriangles(triangles[i], i);
				materials[i] = Paint(shader, WorkshopHall.Colours[i].Rgb, WorkshopHall.Colours[i].Glow);
			}
			hallMesh.RecalculateBounds();
			GameObject shell = new GameObject("Toy works hall");
			shell.transform.SetParent(transform, false);
			shell.AddComponent<MeshFilter>().sharedMesh = hallMesh;
			shell.AddComponent<MeshRenderer>().sharedMaterials = materials;

			const float entry = WorkshopStageLayout.Entrance, exit = WorkshopStageLayout.Exit;
			SightBarrier(new Vector3(WorkshopStageLayout.Partition, 6.35f, (exit + entry) * 0.5f), new Vector3(1.05f, 7.5f, exit - entry));
			foreach (var (x, y, z, range, intensity) in WorkshopHall.Lights())
			{
				LightAt(new Vector3(x, y, z), range, intensity);
			}
		}

		private static Vector3 Point((float X, float Y, float Z) p) => new Vector3(p.X, p.Y, p.Z);

		private void BuildFactoryFloor()
		{
			floor = new GameObject("Present assembly floor").transform;
			floor.SetParent(transform, false);
			Block("Conveyor bed", steel, new Vector3(49f, 1.23f, 143f), new Vector3(7.2f, 2.2f, 136f));
			Block("Conveyor belt", rubber, new Vector3(49f, 2.45f, 143f), new Vector3(6.3f, 0.36f, 137f));
			for (int i = 0; i < 20; i++)
			{
				Block("Conveyor slat", steel, new Vector3(49f, 2.65f, 78f + i * 6.7f), new Vector3(6.3f, 0.13f, 0.6f));
			}
			Block("Conveyor entry hood", steel, new Vector3(49f, 4.2f, 79.5f), new Vector3(8.2f, 3.1f, 7f));
			Block("Conveyor dispatch hood", steel, new Vector3(49f, 4.2f, 208f), new Vector3(8.2f, 3.1f, 9f));
			for (int i = 0; i < 9; i++)
			{
				conveyorGifts.Add(Gift("Boxed present", floor, i % 3 == 0 ? red : i % 3 == 1 ? green : blue, 1.28f + (i % 3) * 0.29f));
			}
			Block("Loading passage", beam, new Vector3(49f, 10.3f, 250f), new Vector3(20f, 2.4f, 4f));
			Block("Loading passage", beam, new Vector3(40.3f, 4.4f, 250f), new Vector3(2f, 8.8f, 4f));
			Block("Loading passage", beam, new Vector3(57f, 4.4f, 250f), new Vector3(2f, 8.8f, 4f));
			Block("Loading passage screen", rubber, new Vector3(41f, 5.2f, 262f), new Vector3(0.9f, 10.4f, 22f));

			foreach (float z in new[] { 89f, 157f, 194f, 228f })
			{
				Transform pallet = Gift("Wrapped toy", floor, green, 1.8f);
				pallet.localPosition = new Vector3(54.2f, 1.18f, z);
				Transform small = Gift("Wrapped toy", floor, blue, 1.25f);
				small.localPosition = new Vector3(54.4f, 2.7f, z + 0.25f);
			}
			PoseConveyor(0f);
		}

		internal void Tick(float dt, float playerDistance, BossBrain brain)
		{
			// The hall's distance depends on how many laps came before it; it is NaN until the Toy Works road is on the drive.
			float anchor = path.Unrolled(WorkshopStageLayout.Leg, WorkshopStageLayout.Local, playerDistance);
			if (!float.IsNaN(anchor))
			{
				float approach = playerDistance - anchor;
				if (approach >= WorkshopStageLayout.Entrance - 250f && approach < WorkshopStageLayout.Exit + 250f)
				{
					PoseConveyor(brain.Elapsed);
				}
			}
			if (complete)
			{
				return;
			}
			// The scene runs on the truck's distance (BossBrain.WorkshopScene): the truck crawls through the hall while it plays.
			float scene = brain.WorkshopScene;
			if (float.IsNaN(scene))
			{
				if (playing)
				{
					Finish();
				}
				return;
			}
			if (scene < 0f)
			{
				return;
			}
			if (scene >= WorkshopStageLayout.SceneDuration)
			{
				if (playing)
				{
					Mod.Info("The Workshop Yeti landed on the truck's roof with the present.");
				}
				Finish();
				return;
			}
			if (!playing)
			{
				playing = true;
				Mod.Info($"Yeti present grab started on the Workshop floor (truck at {brain.Distance:0}, {brain.Speed:0} units/s).");
			}
			PoseScene(scene);
		}

		/// <summary>Grab at the counter, run to the loading passage, out past the hall's far end, then leap into the rear bay.</summary>
		private void PoseScene(float scene)
		{
			const float grab = WorkshopStageLayout.GrabDuration;
			const float leapAt = WorkshopStageLayout.SceneDuration - WorkshopStageLayout.LeapDuration;
			float run = Mathf.Max(0f, scene - grab);
			Vector3 at;
			float facing;
			if (scene < grab + WorkshopStageLayout.RunDuration)
			{
				float t = Mathf.Clamp01(run / WorkshopStageLayout.RunDuration);
				at = new Vector3(34f + 13f * t * t, 0f, Mathf.Lerp(WorkshopStageLayout.ActorStart, WorkshopStageLayout.ActorExit, t));
				facing = Mathf.Lerp(70f, 5f, Mathf.Clamp01(run * 4f));
			}
			else
			{
				// Behind the passage screen (x 41, to z 273) first, then in toward the take-off past the far wall.
				float t = Mathf.Clamp01((scene - grab - WorkshopStageLayout.RunDuration) / WorkshopStageLayout.OutRunDuration);
				float z = Mathf.Lerp(WorkshopStageLayout.ActorExit, WorkshopStageLayout.LeapZ, t);
				float veer = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(282f, WorkshopStageLayout.LeapZ, z));
				at = new Vector3(Mathf.Lerp(47f, WorkshopStageLayout.LeapX, veer), 0f, z);
				facing = Mathf.Lerp(5f, -18f, veer);
			}
			float bounce = run > 0f ? 0.42f * Mathf.Abs(Mathf.Sin(run * 1.42f * Mathf.PI * 2f / WorkshopStageLayout.RunCycle)) : 0f;
			at.y = 0.31f + bounce;
			Quaternion rotation = Quaternion.Euler(0f, facing, 0f);
			if (scene < leapAt)
			{
				truck.PoseWorkshopYeti(transform, at, rotation, scene, run);
			}
			else
			{
				float s = Mathf.Clamp01((scene - leapAt) / WorkshopStageLayout.LeapDuration);
				var takeOff = new Vector3(WorkshopStageLayout.LeapX, 0.31f, WorkshopStageLayout.LeapZ);
				truck.LeapYeti(transform.TransformPoint(takeOff), transform.rotation * Quaternion.Euler(0f, -18f, 0f), s, run);
			}
			if (scene >= WorkshopStageLayout.Pickup)
			{
				stolenGift.gameObject.SetActive(true);
				stolenGift.SetPositionAndRotation(truck.RoofGrip, truck.RoofRotation * Quaternion.Euler(12f, 0f, 18f));
			}
		}

		private void Finish()
		{
			playing = false;
			complete = true;
			stolenGift.gameObject.SetActive(false);
			truck.SeatRoofYeti();
		}

		private void PoseConveyor(float time)
		{
			for (int i = 0; i < conveyorGifts.Count; i++)
			{
				Transform gift = conveyorGifts[i];
				gift.localPosition = new Vector3(48.3f + (i % 2) * 1.2f,
					2.67f + gift.localScale.y * 0.5f, 77f + (i * 14.8f + time * 4.5f) % 131f);
			}
		}

		private Transform Gift(string name, Transform parent, Material wrap, float size)
		{
			Transform box = WorkshopProps.Cube(parent, cube, wrap, Vector3.zero, new Vector3(size, size, size));
			box.name = name;
			WorkshopProps.Cube(box, cube, ribbon, Vector3.zero, new Vector3(0.17f, 1.022f, 1.022f));
			WorkshopProps.Cube(box, cube, ribbon, Vector3.zero, new Vector3(1.022f, 1.022f, 0.15f));
			return box;
		}

		private void Block(string name, Material material, Vector3 center, Vector3 size, bool solid = false)
		{
			Transform part = WorkshopProps.Cube(transform, cube, material, center, size);
			part.name = name;
			if (solid)
			{
				part.gameObject.AddComponent<BoxCollider>();
			}
		}

		private void SightBarrier(Vector3 center, Vector3 size)
		{
			GameObject barrier = new GameObject("Factory window barrier");
			barrier.transform.SetParent(transform, false);
			barrier.transform.localPosition = center;
			barrier.AddComponent<BoxCollider>().size = size;
		}

		private void LightAt(Vector3 position, float range, float intensity)
		{
			Light light = new GameObject("Workshop light").AddComponent<Light>();
			light.transform.SetParent(transform, false);
			light.transform.localPosition = position;
			light.type = LightType.Point;
			light.color = new Color(1f, 0.81f, 0.57f);
			light.range = range;
			light.intensity = intensity;
		}

		private Material Paint(Shader shader, int rgb, float glow)
		{
			Color color = new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
			Material material = new Material(shader) { color = color };
			material.SetFloat("_Smoothness", 0f);
			material.EnableKeyword("_EMISSION");
			material.SetColor("_EmissionColor", color * glow);
			paints.Add(material);
			return material;
		}

		private void OnDestroy()
		{
			Object.Destroy(cube);
			if (hallMesh != null)
			{
				Object.Destroy(hallMesh);
			}
			foreach (Material paint in paints)
			{
				Object.Destroy(paint);
			}
		}
	}
}
