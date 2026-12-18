using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Builds the test course after Stadium's Awake calls and before its grid and countdown start.</summary>
	internal sealed class Track
	{
		// Scene loading, floor-layer reuse and grid relocation follow HalfGripMods/mods/Highway/src/HighwayScene.cs
		// at 47d3babfc4fc1f1da1fcc9283099f8b1e2800ba5.
		private static Track current;

		private readonly Scene scene;
		private readonly GameObject root;
		private readonly List<Object> assets = new List<Object>();
		private readonly Stack<Action> restore = new Stack<Action>();
		private TrackManager manager;
		private PointToPoint route;

		internal static PointToPoint RouteFor(LapManager laps) =>
			current != null && current.manager.lapManager == laps ? current.route : null;

		internal static bool IsOpenLine(List<Vector3> points) =>
			current != null && current.route.Path.UsesSamples(points);

		private Track(Scene scene)
		{
			this.scene = scene;
			root = new GameObject("SantasWorkshopCourse");
		}

		internal static void OnSceneLoaded(Scene scene, string modFolder, Harmony harmony)
		{
			if (scene.name != "SCENE_TRACK_1_RaceTrack" || !MapEntry.IsActive)
			{
				return;
			}
			Unload();
			Track course = new Track(scene);
			try
			{
				SceneManager.MoveGameObjectToScene(course.root, scene);
				course.Build(modFolder);
				current = course;
				MiniMapCompatibility.Install(harmony);
				RoomWrecks.Install(harmony);
				RoomTowVelocity.Install(harmony);
				RpgBlasts.Install(harmony);
			}
			catch (Exception e)
			{
				course.Dispose();
				Mod.Log.LogWarning("Could not build Santa's Workshop in Stadium: " + e);
			}
		}

		internal static void OnSceneUnloaded(Scene scene)
		{
			if (current != null && current.scene == scene)
			{
				Unload();
			}
		}

		internal static void Unload()
		{
			Track course = current;
			current = null;
			course?.Dispose();
		}

		private void Dispose()
		{
			if (root != null && root.scene.isLoaded)
			{
				while (restore.Count > 0)
				{
					restore.Pop()();
				}
				root.SetActive(false);
				Object.Destroy(root);
			}
			foreach (Object asset in assets)
			{
				Object.Destroy(asset);
			}
		}

		private void Build(string modFolder)
		{
			GameObject[] roots = scene.GetRootGameObjects();
			Transform environment = roots.FirstOrDefault(go => go.name == "ENVIROMENT")?.transform;
			manager = roots.FirstOrDefault(go => go.name == "RACE_MANAGER")?.GetComponent<TrackManager>();
			Transform ground = environment?.Find("Ground");
			Transform stadiumTrack = environment?.Find("Track");
			Transform semaphore = environment?.Find("RaceStarterSemaphore");
			if (ground == null || stadiumTrack == null || semaphore == null || manager == null ||
				manager.lapManager == null || manager.playerCarController == null || manager.startingPositionsContainer == null)
			{
				throw new InvalidOperationException("Stadium's course, start lights or race references are missing.");
			}

			Transform grid = manager.startingPositionsContainer.transform;
			Transform playerSlot = grid.Find("PlayerPosition");
			Transform[] aiSlots = grid.Cast<Transform>().Where(t => t.gameObject.activeInHierarchy && t.name != "PlayerPosition").ToArray();
			if (playerSlot == null || aiSlots.Length != TestRoute.GridSize - 1)
			{
				throw new InvalidOperationException("Expected Stadium's normal player slot and five AI slots.");
			}

			PathManager line = BuildLine();
			Shader shader = ground.GetComponent<MeshRenderer>().sharedMaterial.shader;
			TestRoute.Surface road = BuildSurfaces(ground.gameObject.layer, shader);
			CourseWalls.Place(root.transform, shader, assets);

			// Prepare the generated course first. Any failure before this point leaves Stadium intact.
			Hide(ground);
			Hide(stadiumTrack);
			foreach (string name in new[] { "Decoration/Outside", "Decoration/Bridge", "Decoration/TowerDamaged" })
			{
				Hide(environment.Find(name));
			}
			Hide(manager.transform.Find("HazardsSpawner"));
			TrackScatter scatter = manager.GetComponent<TrackScatter>();
			if (scatter != null && scatter.enabled)
			{
				restore.Push(() => scatter.enabled = true);
				scatter.enabled = false;
			}

			LapManager laps = manager.lapManager;
			PathManager originalLine = laps.trackLine;
			List<PathManager> originalAiLines = laps.enemyTrackLines;
			restore.Push(() =>
			{
				laps.trackLine = originalLine;
				laps.enemyTrackLines = originalAiLines;
			});
			laps.trackLine = line;
			laps.enemyTrackLines = new List<PathManager> { line };

			RouteDressing.Place(root.transform, shader);
			PlaceGrid(playerSlot, aiSlots, semaphore);
			BossChase.Place(root.transform, manager, route.Path, shader, ground.gameObject.layer, modFolder, road);
			ArcticFinale.Place(root.transform, manager, shader, modFolder);
			ArcticStart.Place(root.transform, manager, route.Path, shader, modFolder);
			Physics.SyncTransforms();
			Mod.Info($"Built Santa's Workshop loop chase ({CourseLayout.Legs.Length} roads, {line.sampledPoints.Count} racing-line samples, six grid slots).");
		}

		/// <summary>The Workshop road's surface grip (a stock road is 1): see <see cref="BuildSurfaces"/>.</summary>
		internal const float RoadGrip = 1.2f;

		private PathManager BuildLine()
		{
			GameObject path = Child("Workshop racing line");
			path.SetActive(false);
			route = path.AddComponent<PointToPoint>();
			PathManager line = path.AddComponent<PathManager>();
			line.ignoreTrackWidth = false;
			line.considerHeightVariations = false;
			foreach (Vector3 point in TestRoute.ControlPoints())
			{
				Transform waypoint = new GameObject("Waypoint").transform;
				waypoint.SetParent(path.transform, false);
				waypoint.localPosition = point;
				// The stock line reads each waypoint's height scale as the road's grip, for the AI's corner speeds.
				waypoint.localScale = new Vector3(TestRoute.HalfWidth, RoadGrip, TestRoute.HalfWidth);
				waypoint.gameObject.AddComponent<PathControlPointEditorController>();
			}
			path.SetActive(true);
			int samples = line.sampledPoints.Count;
			if (samples < 2 || line.trackLength <= TestRoute.Staging + TestRoute.Runoff)
			{
				throw new InvalidOperationException("The open course did not sample from staging to runoff.");
			}
			line.lanes = new List<Lane>
			{
				new Lane { offsets = new float[samples] },
				new Lane { offsets = Enumerable.Repeat(-9f, samples).ToArray() },
				new Lane { offsets = Enumerable.Repeat(9f, samples).ToArray() }
			};
			route.Path = new ChasePath(new LoopCourse(), line.sampledPoints);
			return line;
		}

		private TestRoute.Surface BuildSurfaces(int floorLayer, Shader shader)
		{
			Material asphalt = MakeMaterial(shader, new Color(0.16f, 0.20f, 0.27f));
			Material snow = MakeMaterial(shader, new Color(0.68f, 0.76f, 0.84f));
			var (road, paint, field) = TestRoute.BuildSurfaces(CourseLayout.Legs);
			HandlingModifier snowHandling = AddSurface("Snowfield", field, snow, floorLayer, true).AddComponent<HandlingModifier>();
			snowHandling.gripModifier = 0.7f;
			snowHandling.resistanceModifier = 2f;
			// Owner (2026-12-05): the roads were too slippery. Mountain Night's snow weather leaves a plain road 0.95 of its dry grip;
			// the Workshop's asphalt is gritted to 1.2 (1.2^1.1 x 0.95 = 1.16 after the weather), so it holds about 22% better.
			HandlingModifier roadHandling = AddSurface("Test road", road, asphalt, floorLayer, true).AddComponent<HandlingModifier>();
			roadHandling.gripModifier = RoadGrip;
			roadHandling.resistanceModifier = 1f;
			roadHandling.suspensionOffset = 0f;
			roadHandling.background = false;
			AddSurface("Edge lines, start stripe and finish stripe", paint, snow, floorLayer, false);
			var zonePaint = MakeMaterial(shader, new Color(0.95f, 0.66f, 0.31f));
			AddSurface("Zone entrance stripes", BuildZoneMarks(), zonePaint, floorLayer, false);
			return road;
		}

		/// <summary>Amber shoulder stripes where each zone begins: the loop merges, the Workshop and the exit road.</summary>
		private static TestRoute.Surface BuildZoneMarks()
		{
			var marks = new TestRoute.Surface();
			var entrances = new (int Leg, float Local)[]
			{
				(CourseLayout.PoleLoop, CourseLayout.Merge(1)), (CourseLayout.VillageLoop, CourseLayout.Merge(2)),
				(CourseLayout.VillageToLake, CourseLayout.WorkshopZoneStart), (CourseLayout.LakeLoop, CourseLayout.Merge(3)),
				(CourseLayout.Exit, 300f),
			};
			foreach (var (leg, start) in entrances)
			{
				for (int stripe = 2; stripe >= 0; stripe--)
				{
					float local = start - stripe * 7f;
					var a = ChasePath.OnLeg(leg, local - 2f);
					var b = ChasePath.OnLeg(leg, local);
					Vector3 sideA = Vector3.Cross(Vector3.up, a.Forward);
					Vector3 sideB = Vector3.Cross(Vector3.up, b.Forward);
					Vector3 from = a.Point + Vector3.up * 0.04f;
					Vector3 to = b.Point + Vector3.up * 0.04f;
					marks.Quad(from - sideA * 19.5f, from - sideA * 14f, to - sideB * 19.5f, to - sideB * 14f);
					marks.Quad(from + sideA * 14f, from + sideA * 19.5f, to + sideB * 14f, to + sideB * 19.5f);
				}
			}
			return marks;
		}

		private GameObject AddSurface(string name, TestRoute.Surface surface, Material material, int layer, bool collides)
		{
			Mesh mesh = new Mesh { name = name };
			assets.Add(mesh);
			if (surface.Vertices.Count > ushort.MaxValue)
			{
				mesh.indexFormat = IndexFormat.UInt32;
			}
			mesh.SetVertices(surface.Vertices);
			mesh.SetTriangles(surface.Triangles, 0);
			mesh.RecalculateNormals();

			GameObject part = Child(name);
			part.layer = layer;
			part.AddComponent<MeshFilter>().sharedMesh = mesh;
			part.AddComponent<MeshRenderer>().sharedMaterial = material;
			if (collides)
			{
				part.tag = "Floor";
				part.AddComponent<MeshCollider>().sharedMesh = mesh;
			}
			return part;
		}

		private Material MakeMaterial(Shader shader, Color color)
		{
			Material material = new Material(shader) { color = color };
			assets.Add(material);
			material.SetFloat("_Smoothness", 0.05f);
			return material;
		}

		private GameObject Child(string name)
		{
			GameObject child = new GameObject(name);
			child.transform.SetParent(root.transform, false);
			return child;
		}

		private void Hide(Transform target)
		{
			if (target != null && target.gameObject.activeSelf)
			{
				restore.Push(() => target.gameObject.SetActive(true));
				target.gameObject.SetActive(false);
			}
		}

		private void Move(Transform target, Vector3 position)
		{
			Vector3 original = target.position;
			restore.Push(() => target.position = original);
			target.position = position;
		}

		private void PlaceGrid(Transform playerSlot, Transform[] aiSlots, Transform semaphore)
		{
			for (int i = 0; i < aiSlots.Length; i++)
			{
				Move(aiSlots[i], TestRoute.GridSlot(i));
			}

			CarControllerNew player = manager.playerCarController;
			Vector3 original = player.transform.position;
			Vector3 target = TestRoute.GridSlot(TestRoute.GridSize - 1) + Vector3.up * (original.y - playerSlot.position.y);
			Move(playerSlot, TestRoute.GridSlot(TestRoute.GridSize - 1));
			restore.Push(() => MovePlayer(player, original));
			MovePlayer(player, target);

			Move(semaphore, new Vector3(5f, semaphore.position.y, TestRoute.StartZ));
		}

		private static void MovePlayer(CarControllerNew player, Vector3 position)
		{
			AudioListener listener = player.GetComponentInChildren<AudioListener>();
			bool mute = listener != null && listener.enabled;
			if (mute)
			{
				listener.enabled = false;
			}
			player.transform.position = position;
			Rigidbody body = player.rb != null ? player.rb : player.GetComponent<Rigidbody>();
			if (body != null)
			{
				body.position = position;
				body.linearVelocity = Vector3.zero;
				body.angularVelocity = Vector3.zero;
			}
			if (mute)
			{
				listener.enabled = true;
			}
		}

		[HarmonyPatch(typeof(TrackManager), "PrepareRace")]
		private static class StageResult
		{
			[HarmonyPriority(Priority.Last)]
			private static void Postfix(TrackManager __instance)
			{
				if (current != null && current.manager == __instance)
				{
				// The stock results use completed laps for the mean time. One completed stage supplies that result.
					__instance.lapManager.maxLaps = 1;
				}
			}
		}
	}
}
