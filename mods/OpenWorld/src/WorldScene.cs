using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// Turns the Tokyo scene into the Open World when an Open World race loads. Runs on <c>sceneLoaded</c>: after every Awake and before
	/// any Start, so the lap counter, the grid and the reset logic all find the new layout.
	///
	/// Tokyo is the host because its city pieces (buildings, lamps, barriers) are what the towns will be furnished with; the Forest's
	/// trees, fences and grass come from the main menu, which is loaded with every scene. Tokyo's own arena, ground, city and train are
	/// hidden. The game still needs a track line (the lap counter, the reset logic and the Multiplayer mod's grid all read it), so a small
	/// loop round the spawn is made; lap counting and resets are then taken over in <see cref="Patches"/>, since a free-roam race has no lap.
	/// </summary>
	internal static class WorldScene
	{
		/// <summary>Radius of the token track loop round the spawn.</summary>
		private const float LoopRadius = 120f;

		/// <summary>Tokyo's own pieces under ENVIROMENT that are hidden: the arena, its ground, the city, the train, the lane dividers.</summary>
		private static readonly string[] HiddenParts = { "TrackArena5", "Terrain", "Decoration", "TrainAssembly", "LaneDelimiter" };

		private static GameObject root;
		private static readonly List<GameObject> hidden = new List<GameObject>();
		private static Collider rainPlane;
		private static bool hintsChanged;

		/// <summary>True while an Open World race is loaded and built.</summary>
		internal static bool Loaded => root != null && Origin.Active;

		internal static void OnSceneLoaded(Scene scene)
		{
			Clear();
			if (Mod.Map == null || RunState.ActiveMap != Mod.Map)
			{
				return;
			}
			TrackManager tm = UnityEngine.Object.FindFirstObjectByType<TrackManager>();
			if (tm == null || tm.playerCarController == null || tm.lapManager == null || tm.lapManager.trackLine == null)
			{
				Mod.Log.LogWarning("An Open World race loaded without a track manager, player car or track line; nothing is built.");
				return;
			}
			try
			{
				Build(scene, tm);
			}
			catch (Exception e)
			{
				Mod.Log.LogError("The Open World could not be built: " + e);
			}
		}

		internal static void Unload()
		{
			if (root != null)
			{
				UnityEngine.Object.Destroy(root);
			}
			foreach (GameObject go in hidden)
			{
				if (go != null)
				{
					go.SetActive(true);
				}
			}
			if (rainPlane != null)
			{
				rainPlane.enabled = true;
			}
			Clear();
		}

		/// <summary>Forgets the last world (its objects went with their scene).</summary>
		private static void Clear()
		{
			root = null;
			hidden.Clear();
			rainPlane = null;
			Origin.Reset(false);
			if (hintsChanged)
			{
				PlayerResetLogic.noHints = false;
				PlayerResetLogic.noWrongWay = false;
				hintsChanged = false;
			}
		}

		private static void Build(Scene scene, TrackManager tm)
		{
			float started = Time.realtimeSinceStartup;
			GameObject env = scene.GetRootGameObjects().FirstOrDefault(g => g.name == "ENVIROMENT");
			if (env == null)
			{
				throw new InvalidOperationException("this scene has no ENVIROMENT object, so it is not the Tokyo scene");
			}
			Shader lit = LitShader(scene);

			foreach (string name in HiddenParts)
			{
				Hide(env.transform.Find(name));
			}
			// Tokyo's hazard spots and scattered props sit on the old lap.
			foreach (GameObject go in scene.GetRootGameObjects())
			{
				if (go.name == "HazardsSpawner" || go.name == "Scattered")
				{
					Hide(go.transform);
				}
			}
			Transform rain = env.transform.Find("Weather/ParticleColliderPlane");
			if (rain != null && rain.TryGetComponent(out rainPlane))
			{
				rainPlane.enabled = false;
			}

			Network.Ensure();
			Mod.Log.LogInfo("World layout: " + Rivers.All.Count + " rivers, " + Rivers.LakeCount + " lakes, " + Places.All.Count + " towns, villages and farms, " + Network.Roads.Count + " roads (" + Network.LinkCount + " back road links), " + Network.BuildMs.ToString("0") + " ms");
			Mod.Log.LogInfo("Courses: " + Circuit.Report + "; " + Rally.Report + "; " + HillClimb.Report);
			Mod.Log.LogInfo("Shoopz (the start): " + Town.ShoopzReport + ", " + Town.SpawnBays + " bays");
			Mod.Log.LogInfo("Road signs: " + Signs.NameSigns + " place-name signs, " + Signs.Fingerposts + " fingerposts with " + Signs.Fingers + " fingers, green boards for the lights at " + Signs.Overheads.Count + " junctions, lettering " + Signs.AtlasW + " x " + Signs.AtlasH + "; " + Signs.Report);

			// The scene's 0,0 is put at the spawn, so the start is as precise as anywhere else.
			Origin.Reset(true);
			Origin.Begin(Network.SpawnX, Network.SpawnZ, Streamer.TileSize);
			// Free roam: no "Hold R to reset" when far from the token loop, no "Wrong way".
			PlayerResetLogic.noHints = true;
			PlayerResetLogic.noWrongWay = true;
			hintsChanged = true;

			int groundLayer = LayerMask.NameToLayer("Floor");
			root = new GameObject("OpenWorld");
			SceneManager.MoveGameObjectToScene(root, scene);
			Streamer streamer = root.AddComponent<Streamer>();
			Trees.Capture();
			Foliage foliage = root.AddComponent<Foliage>();
			foliage.Setup(lit);
			Material ground = GroundMaterial(lit), verge = RoadMesh.VergeMaterial(lit), sidewalk = RoadMesh.SidewalkMaterial(lit), gravel = CircuitMesh.GravelMaterial(lit);
			Material[] roads = RoadMesh.Materials(lit), tracks = RoadMesh.TrackMaterials(lit), circuit = CircuitMesh.Materials(lit), buildings = Buildings.Materials(lit);
			Material water = WaterMaterial(lit);
			streamer.Setup(tm.playerCarController, ground, groundLayer >= 0 ? groundLayer : 0, roads, verge, sidewalk, tracks, water, 0, buildings, circuit, gravel, foliage);
			// Made for this race and kept from Unity's unloading (HideAndDontSave): freed with the world, or every race would add another set.
			WorldAssets assets = root.AddComponent<WorldAssets>();
			assets.Add(roads);
			assets.Add(tracks);
			assets.Add(circuit);
			assets.Add(buildings);
			assets.Add(ground, verge, sidewalk, gravel, water);
			// The far view past the tiles, with the ground's look (so the wet weather darkens it too) and its own sea.
			FarView far = root.AddComponent<FarView>();
			Material farGround = FarView.MakeMaterial(ground, "OpenWorld Far"), farSea = FarView.MakeMaterial(ground, "OpenWorld Far Sea");
			if (farSea.HasProperty("_Smoothness"))
			{
				farSea.SetFloat("_Smoothness", 0.7f);
			}
			far.Setup(farGround, farSea, groundLayer >= 0 ? groundLayer : 0);
			streamer.Far = far;
			// The sky wets the surfaces: the paved ones shine, the rest only darken.
			List<Material> paved = new List<Material>(roads) { sidewalk };
			paved.AddRange(circuit);
			List<Material> unpaved = new List<Material>(tracks) { verge, gravel, ground, farGround };
			root.AddComponent<Sky>().Setup(tm, paved.ToArray(), unpaved.ToArray());
			// The deer, drawn from the race's seed as the sky is (placed on a worker; seen once they are).
			root.AddComponent<Deer>().Setup(tm, lit);
			// The traffic, from the race's seed too (its plans made on a worker; simulated and drawn once they are).
			root.AddComponent<TrafficCars>().Setup(tm, lit, assets);
			// The traffic lights, each on its fixed-time plan from the race clock (laid out on a worker; built once they are).
			root.AddComponent<SignalHeads>().Setup(tm, lit, assets);
			// The highway's guard rail, laid out once the lights are (it keeps clear of their poles); breakable.
			root.AddComponent<GuardRailView>().Setup(tm, lit, assets);
			// The tractor trailer, for now only parked in front of the car on a debug key to be looked at.
			root.AddComponent<TruckShow>().Setup(tm, lit, assets);

			PlaceGrid(tm, env, out Vector3 forward);
			assets.Add(Tunnels(lit, roads[RoadMesh.Concrete]));
			Rewire(tm, forward);
			streamer.BuildAround(Network.SpawnX, Network.SpawnZ, 2);
			root.AddComponent<Garage>().Setup(tm, lit);
			root.AddComponent<GameMode>().Setup(tm);
			root.AddComponent<EventRace>().Setup(tm, lit);
			RaiseCameras();

			Mod.Log.LogInfo("Open World built: " + (WorldGen.Half * 2.0 / 3300.0).ToString("0.0") + " km square, seed " + WorldGen.Seed.ToString("X") + ", " + streamer.Loaded + " tiles at the spawn, "
				+ ((Time.realtimeSinceStartup - started) * 1000f).ToString("0") + " ms");
		}

		private static void Hide(Transform t)
		{
			if (t != null && t.gameObject.activeSelf)
			{
				t.gameObject.SetActive(false);
				hidden.Add(t.gameObject);
			}
		}

		/// <summary>
		/// The scene's lit shader, taken from one of its own renderers (a shader no material in the build uses may be stripped from the
		/// game, so Shader.Find is only the fallback).
		/// </summary>
		private static Shader LitShader(Scene scene)
		{
			foreach (GameObject go in scene.GetRootGameObjects())
			{
				foreach (MeshRenderer r in go.GetComponentsInChildren<MeshRenderer>(true))
				{
					Material m = r.sharedMaterial;
					if (m != null && m.shader != null && m.shader.name == "Universal Render Pipeline/Lit")
					{
						return m.shader;
					}
				}
			}
			return Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default");
		}

		/// <summary>The ground's material: white, each tile's own land-use texture is set on its renderer.</summary>
		private static Material GroundMaterial(Shader shader)
		{
			Material m = new Material(shader);
			Color grass = Color.white;
			if (m.HasProperty("_BaseColor"))
			{
				m.SetColor("_BaseColor", grass);
			}
			if (m.HasProperty("_Color"))
			{
				m.SetColor("_Color", grass);
			}
			if (m.HasProperty("_Smoothness"))
			{
				m.SetFloat("_Smoothness", 0.05f);
			}
			if (m.HasProperty("_Metallic"))
			{
				m.SetFloat("_Metallic", 0f);
			}
			m.name = "OpenWorld Ground";
			m.hideFlags = HideFlags.HideAndDontSave;
			Mod.Info("Ground material: shader " + m.shader.name);
			return m;
		}

		/// <summary>Rivers, lakes and the sea: a deep, slightly glossy blue.</summary>
		private static Material WaterMaterial(Shader shader)
		{
			Material m = new Material(shader) { name = "OpenWorld Water", hideFlags = HideFlags.HideAndDontSave };
			Color water = new Color(0.17f, 0.31f, 0.47f);
			if (m.HasProperty("_BaseColor"))
			{
				m.SetColor("_BaseColor", water);
			}
			if (m.HasProperty("_Color"))
			{
				m.SetColor("_Color", water);
			}
			if (m.HasProperty("_Smoothness"))
			{
				m.SetFloat("_Smoothness", 0.75f);
			}
			return m;
		}

		/// <summary>
		/// A tunnel mouth where each road leaves the world: a concrete portal in the cutting at the road's end, dark inside. The trunk's two
		/// (<see cref="Wrap"/>) are open: a dark tunnel with a floor at the road's height, walls, a roof and a back wall, driven into until
		/// the car comes out of the other one. The road north's is shut by a solid block behind the dark so nobody drives in. The concrete
		/// is the roads' own; the dark is returned, to be freed with the world.
		/// </summary>
		private static Material Tunnels(Shader shader, Material concrete)
		{
			Material dark = new Material(shader) { name = "OpenWorld Tunnel", hideFlags = HideFlags.HideAndDontSave };
			if (dark.HasProperty("_BaseColor"))
			{
				dark.SetColor("_BaseColor", new Color(0.02f, 0.02f, 0.03f));
			}
			if (dark.HasProperty("_Color"))
			{
				dark.SetColor("_Color", new Color(0.02f, 0.02f, 0.03f));
			}
			for (int i = 0; i < Network.Portals.Count; i++)
			{
				Network.Portal p = Network.Portals[i];
				GameObject portal = new GameObject(Wrap.Open(i) ? "Tunnel (wraps round)" : "Tunnel");
				portal.transform.SetParent(root.transform, false);
				Vector3 outward = new Vector3((float)p.DirX, 0f, (float)p.DirZ);
				portal.transform.SetPositionAndRotation(Origin.Local(p.X, (float)(p.Y + Network.Lift), p.Z), Quaternion.LookRotation(outward, Vector3.up));
				float width = (float)p.Half * 2f + 8f;
				const float height = 22f;
				Block(portal.transform, concrete, new Vector3(-width / 2f - 3f, height / 2f, 0f), new Vector3(6f, height + 4f, 6f));
				Block(portal.transform, concrete, new Vector3(width / 2f + 3f, height / 2f, 0f), new Vector3(6f, height + 4f, 6f));
				Block(portal.transform, concrete, new Vector3(0f, height + 4f, 0f), new Vector3(width + 12f, 8f, 6f));
				if (!Wrap.Open(i))
				{
					Block(portal.transform, dark, new Vector3(0f, height / 2f, 6f), new Vector3(width, height, 6f));
					continue;
				}
				// Open: from the inside the walls' own faces are seen, so the driver's eye inside it sees only the dark.
				float length = (float)Wrap.Length;
				Block(portal.transform, dark, new Vector3(0f, -0.5f, length / 2f), new Vector3(width + 4f, 1f, length));
				Block(portal.transform, dark, new Vector3(-width / 2f - 1f, height / 2f, length / 2f + 1.5f), new Vector3(2f, height + 2f, length - 3f));
				Block(portal.transform, dark, new Vector3(width / 2f + 1f, height / 2f, length / 2f + 1.5f), new Vector3(2f, height + 2f, length - 3f));
				Block(portal.transform, dark, new Vector3(0f, height + 1f, length / 2f + 1.5f), new Vector3(width + 4f, 2f, length - 3f));
				GameObject back = Block(portal.transform, dark, new Vector3(0f, height / 2f, length + 1f), new Vector3(width + 4f, height + 2f, 2f));
				// Seen, not solid (see Wrap.Length).
				UnityEngine.Object.Destroy(back.GetComponent<Collider>());
			}
			Mod.Info("Tunnel mouths: " + Network.Portals.Count + (Wrap.A >= 0 ? ", the trunk's two open (the highway wraps round)" : ""));
			return dark;
		}

		private static GameObject Block(Transform parent, Material material, Vector3 at, Vector3 size)
		{
			GameObject block = GameObject.CreatePrimitive(PrimitiveType.Cube);
			block.name = "Portal";
			block.transform.SetParent(parent, false);
			block.transform.localPosition = at;
			block.transform.localScale = size;
			block.GetComponent<MeshRenderer>().sharedMaterial = material;
			return block;
		}

		/// <summary>
		/// The game's start lights (Tokyo's semaphore), kept for the events' starts (<see cref="EventRace"/> hangs them over a course's start
		/// line and shows them only while its race needs them); hidden at the spawn, where nothing starts. Hidden before any Start, so the
		/// game's own countdown at the scene's start finds no lights and lets the car go at once.
		/// </summary>
		internal static GameObject StartLights;

		/// <summary>
		/// The spawn: the scene's start slots each in a bay at Shoopz (<see cref="Town.SpawnBay"/>), facing the store, the player's in the
		/// first (or, without Shoopz, on the main town's road in in pairs, as before); their grid marks hidden. The Multiplayer mod puts the
		/// other players on these slots (and on <see cref="GridSlot"/>'s beyond them, <see cref="MultiplayerLink"/>), each at its slot's
		/// height. The start lights are put away (<see cref="StartLights"/>).
		/// </summary>
		private static void PlaceGrid(TrackManager tm, GameObject env, out Vector3 forward)
		{
			CarControllerNew car = tm.playerCarController;
			Transform container = tm.startingPositionsContainer != null ? tm.startingPositionsContainer.transform : null;
			Transform playerSlot = Traverse.Create(tm).Field("playerStart").GetValue<Transform>();
			if (playerSlot == null && container != null)
			{
				playerSlot = container.Cast<Transform>().FirstOrDefault(t => t.name == "PlayerPosition");
			}
			float lift = playerSlot != null ? car.transform.position.y - playerSlot.position.y : 0.5f;
			forward = new Vector3((float)Network.SpawnDirX, 0f, (float)Network.SpawnDirZ);
			Quaternion heading = Quaternion.LookRotation(forward, Vector3.up);
			// The slots face the way the cars do (the game's grids face east along a slot's +x: turned so +x runs that way).
			Quaternion slotTurn = heading * Quaternion.Euler(0f, -90f, 0f);
			Vector3 spawn = SlotPoint(0);

			if (container != null)
			{
				int n = 0;
				foreach (Transform slot in container.Cast<Transform>().ToList())
				{
					slot.rotation = slotTurn;
					// No grid marks: the cars start in parking bays.
					foreach (SpriteRenderer mark in slot.GetComponentsInChildren<SpriteRenderer>(true))
					{
						mark.enabled = false;
					}
					// Half a unit over the surface, where the Multiplayer mod's own rule (height 1 on a road at 0.5) would put a car.
					slot.position = SlotPoint(slot.name == "PlayerPosition" ? 0 : ++n) + Vector3.up * 0.5f;
				}
			}

			Transform ct = car.transform;
			AudioListener listener = car.GetComponentInChildren<AudioListener>(true);
			bool listenerOn = listener != null && listener.enabled;
			if (listenerOn)
			{
				listener.enabled = false;
			}
			Vector3 target = spawn + Vector3.up * lift;
			ct.SetPositionAndRotation(target, heading);
			Rigidbody body = car.rb != null ? car.rb : car.GetComponent<Rigidbody>();
			if (body != null)
			{
				body.position = target;
				body.rotation = heading;
				body.linearVelocity = Vector3.zero;
				body.angularVelocity = Vector3.zero;
			}
			if (listenerOn)
			{
				listener.enabled = true;
			}
			Physics.SyncTransforms();

			StartLights = null;
			Transform semaphore = env.transform.Find("RaceStarterSemaphore");
			if (semaphore != null)
			{
				// Where the events find them: over the road by the spawn, as high above it as Tokyo's hang above its own; put away.
				Vector3 at = spawn + forward * 30f;
				semaphore.position = new Vector3(at.x, spawn.y + semaphore.position.y, at.z);
				StartLights = semaphore.gameObject;
				StartLights.SetActive(false);
			}
		}

		/// <summary>
		/// World (x, z) of grid slot <paramref name="n"/>: 0 is the spawn (the player's slot). At Shoopz, bay n (any number: past the 20 bays
		/// they come round again, and a respawn finds the first free one); without it, pairs behind the spawn on the road, in the spawn's
		/// lane and the other lane beside it, 18 apart.
		/// </summary>
		internal static void GridSlot(int n, out double x, out double z)
		{
			if (Town.Shoopz != null)
			{
				Town.SpawnBay(n, out x, out z);
				return;
			}
			double back = n == 0 ? 0.0 : 18.0 * ((n - 1) / 2 + 1);
			double side = n == 0 || (n - 1) % 2 == 0 ? 0.0 : Network.SpawnPair;
			// The road's right is (dir z, -dir x).
			x = Network.SpawnX - Network.SpawnDirX * back + Network.SpawnDirZ * side;
			z = Network.SpawnZ - Network.SpawnDirZ * back - Network.SpawnDirX * side;
		}

		/// <summary>The scene point on the surface at grid slot <paramref name="n"/> (a bay's at Shoopz, the road's without it).</summary>
		internal static Vector3 SlotPoint(int n)
		{
			GridSlot(n, out double x, out double z);
			if (Town.Shoopz != null)
			{
				Town.SpawnBayLocal(n, out double u, out double _);
				return Origin.Local(x, (float)(Town.Surface(Town.Shoopz, u) + Network.Lift), z);
			}
			return OnRoad(x, z);
		}

		/// <summary>The scene point on the road surface (or the ground) at world (x, z).</summary>
		private static Vector3 OnRoad(double x, double z)
		{
			return Origin.Local(x, (float)(WorldGen.Height(x, z) + Network.BedDepth), z);
		}

		/// <summary>A token loop round the spawn, starting at the player's slot and heading the way the grid faces.</summary>
		private static void Rewire(TrackManager tm, Vector3 forward)
		{
			LapManager lap = tm.lapManager;
			PathManager line = lap.trackLine;
			foreach (Transform child in line.transform.Cast<Transform>().ToList())
			{
				child.SetParent(null);
				UnityEngine.Object.Destroy(child.gameObject);
			}
			Vector3 right = Vector3.Cross(Vector3.up, forward);
			Vector3 spawn = SlotPoint(0);
			Vector3 centre = spawn + right * LoopRadius;
			const int points = 16;
			for (int i = 0; i < points; i++)
			{
				float a = i * 2f * Mathf.PI / points;
				GameObject point = new GameObject("OW" + (i + 1));
				point.transform.SetParent(line.transform, true);
				point.transform.position = centre - right * (LoopRadius * Mathf.Cos(a)) + forward * (LoopRadius * Mathf.Sin(a)) + Vector3.up;
				point.transform.localScale = new Vector3(12f, 1f, 12f);
				point.AddComponent<PathControlPointEditorController>();
			}
			AccessTools.Method(typeof(PathManager), "InitializePath").Invoke(line, null);
			Traverse.Create(line).Field("snapLanesToGround").SetValue(false);
			try
			{
				line.BakeRacingLine();
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("The token loop's racing line could not be baked (" + e.Message + "); using the plain line.");
				line.RebuildPath();
			}

			lap.enemyTrackLines = new List<PathManager> { line };
			foreach (PathManager other in UnityEngine.Object.FindObjectsByType<PathManager>(FindObjectsSortMode.None))
			{
				if (other != line)
				{
					Hide(other.transform);
				}
			}
			Mod.Info("Token loop: " + line.sampledPoints.Count + " samples, " + line.trackLength.ToString("0") + " m");
		}

		/// <summary>The cameras that draw the world (the dev free-flight one too) draw as far as the tiles reach (Tokyo's draw to 1500 units); never
		/// lowered. With the far view on, <see cref="FarView"/> sets them further.</summary>
		private static void RaiseCameras()
		{
			float needed = (Mod.TileRadius.Value + 0.5f) * Streamer.TileSize;
			foreach (Camera camera in UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
			{
				if ((camera.name == "Main Camera" || camera.name == "OutsideCamera" || camera.name == "FreeFlightCamera") && camera.farClipPlane < needed)
				{
					Mod.Info(camera.name + " draws to " + needed.ToString("0") + " m (was " + camera.farClipPlane.ToString("0") + ")");
					camera.farClipPlane = needed;
				}
			}
		}
	}
}
