using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// The Arctic start (PLAN P1): an ice wall across the staging road hides the parked truck behind the grid and bursts
	/// when the truck's bumper reaches it at green, with a crack as it goes and a thud where each fragment lands, and the
	/// northern lights hang over the Arctic roads. Cosmetic, per machine.
	/// </summary>
	internal sealed class ArcticStart : MonoBehaviour
	{
		// The aurora is a ribbon round the camera, so the camera's far plane (about 1,000 units) and the map's size don't matter.
		private const float AuroraRadius = 700f;
		private const float AuroraBottom = 140f;
		private const float AuroraTop = 420f;
		private const float AuroraArc = 220f;
		private const int AuroraSegments = 40;
		private const float AuroraTiles = 4f;
		// Full over the Arctic start and its road out, and again over the Frozen Lake and the exit; faded between.
		private const float ArcticEastFull = 2200f, ArcticEastNone = 3000f, ExitWestNone = 9300f, ExitWestFull = 10100f;

		private readonly List<Object> owned = new List<Object>();
		private TrackManager manager;
		private Transform[] pieces;
		private Vector3[] restPositions;
		private Quaternion[] restRotations;
		private Vector3[] axes;
		private Transform wall;
		private float breakClock = -1f, greenClock = -1f;
		private bool wallDone;
		private AudioSource crack;
		private AudioSource[] thuds;
		private float[] landTimes;

		private Transform aurora;
		private Mesh auroraMesh;
		private Color32[] auroraColors;
		private float auroraBearing;
		private byte shownAlpha = 255;

		internal static void Place(Transform course, TrackManager manager, ChasePath path, Shader shader, string folder)
		{
			GameObject root = new GameObject("Arctic start");
			root.transform.SetParent(course, false);
			ArcticStart start = root.AddComponent<ArcticStart>();
			start.manager = manager;
			try
			{
				start.BuildWall(path, shader);
			}
			catch (Exception e)
			{
				start.DropWall();
				Mod.Log.LogWarning("Could not build the Arctic ice wall: " + e);
			}
			if (start.wall != null)
			{
				try
				{
					start.BuildSounds(Path.Combine(folder, "arctic"));
				}
				catch (Exception e)
				{
					// The wall still breaks, silently.
					start.crack = null;
					start.thuds = null;
					Mod.Log.LogWarning("Could not load the ice wall's sounds: " + e);
				}
			}
			try
			{
				start.BuildAurora(path, shader, Path.Combine(folder, "arctic", "aurora.png"));
			}
			catch (Exception e)
			{
				if (start.aurora != null)
				{
					Object.Destroy(start.aurora.gameObject);
					start.aurora = null;
				}
				Mod.Log.LogWarning("Could not build the aurora: " + e);
			}
			Mod.Info($"Built the Arctic start (ice wall {(start.wall != null ? "standing" : "missing")}, aurora {(start.aurora != null ? "up" : "missing")}).");
		}

		private void BuildWall(ChasePath path, Shader shader)
		{
			VillageAssets kit = VillageAssets.Create(transform, shader);
			wall = kit.transform;
			wall.gameObject.name = "Arctic ice wall";
			var (point, forward) = path.Sample(IceWallPlan.WallDistance);
			wall.SetPositionAndRotation(new Vector3(point.x, 0f, point.z), Quaternion.LookRotation(new Vector3(forward.x, 0f, forward.z)));
			int count = IceWallPlan.Count;
			pieces = new Transform[count];
			restPositions = new Vector3[count];
			restRotations = new Quaternion[count];
			axes = new Vector3[count];
			for (int i = 0; i < count; i++)
			{
				var (side, up) = IceWallPlan.Rest(i);
				restPositions[i] = new Vector3(side, up, 0f);
				restRotations[i] = Quaternion.identity;
				pieces[i] = kit.Add(ArcticModels.WallPieces[i].Asset, restPositions[i], restRotations[i]);
				pieces[i].localScale = Vector3.one * IceWallPlan.Scale;
				var launch = IceWallPlan.Launch(i);
				axes[i] = new Vector3(launch.AxisX, launch.AxisY, launch.AxisZ);
			}
		}

		/// <summary>
		/// The crack plays from the wall's middle; each fragment carries its own thud for its landing, pitched a little apart
		/// (fixed by its index) so eight landings don't sound like one sample.
		/// </summary>
		private void BuildSounds(string arctic)
		{
			AudioClip crackClip = SleighAssets.ReadPcm(Path.Combine(arctic, "ice-crack.wav"), "Ice wall crack", owned);
			AudioClip thudClip = SleighAssets.ReadPcm(Path.Combine(arctic, "ice-thud.wav"), "Ice fragment thud", owned);
			var middle = new GameObject("Ice wall crack");
			middle.transform.SetParent(wall, false);
			middle.transform.localPosition = Vector3.up * (IceWallPlan.Height * 0.5f);
			crack = Speaker(middle, crackClip, 0.30f, 60f, 1400f);
			thuds = new AudioSource[pieces.Length];
			landTimes = new float[pieces.Length];
			for (int i = 0; i < pieces.Length; i++)
			{
				thuds[i] = Speaker(pieces[i].gameObject, thudClip, 0.225f, 30f, 900f);
				thuds[i].pitch = 0.82f + 0.07f * (i % 5);
				landTimes[i] = IceWallPlan.LandTime(i);
			}
		}

		private static AudioSource Speaker(GameObject host, AudioClip clip, float volume, float near, float far)
		{
			AudioSource source = host.AddComponent<AudioSource>();
			source.clip = clip;
			source.loop = false;
			source.volume = volume;
			source.playOnAwake = false;
			source.spatialBlend = 1f;
			source.rolloffMode = AudioRolloffMode.Linear;
			source.minDistance = near;
			source.maxDistance = far;
			source.dopplerLevel = 0f;
			return source;
		}

		private void BuildAurora(ChasePath path, Shader fallback, string file)
		{
			Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
			{
				name = "Aurora", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat,
			};
			owned.Add(texture);
			if (!ImageConversion.LoadImage(texture, File.ReadAllBytes(file), true))
			{
				throw new InvalidDataException("Could not load " + file);
			}
			// The curtain's rows clamp: only the columns repeat round the ribbon.
			texture.wrapModeV = TextureWrapMode.Clamp;
			Shader sprite = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
			Material material = new Material(sprite != null ? sprite : fallback) { name = "Aurora", mainTexture = texture };
			owned.Add(material);
			if (material.HasProperty("_BaseMap"))
			{
				material.SetTexture("_BaseMap", texture);
			}

			var vertices = new Vector3[(AuroraSegments + 1) * 2];
			var uvs = new Vector2[vertices.Length];
			auroraColors = new Color32[vertices.Length];
			var triangles = new int[AuroraSegments * 6];
			for (int i = 0; i <= AuroraSegments; i++)
			{
				float f = (float)i / AuroraSegments;
				float angle = (f - 0.5f) * AuroraArc * Mathf.Deg2Rad;
				// A gentle sag and rise along the ribbon keeps it from reading as a ring.
				float lift = 40f * Mathf.Sin(f * Mathf.PI * 2.3f);
				var flat = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * AuroraRadius;
				vertices[i * 2] = flat + Vector3.up * (AuroraBottom + lift);
				vertices[i * 2 + 1] = flat + Vector3.up * (AuroraTop + lift);
				uvs[i * 2] = new Vector2(f * AuroraTiles, 0f);
				uvs[i * 2 + 1] = new Vector2(f * AuroraTiles, 1f);
				// The ends fade out so the ribbon has no hard edge in the sky.
				byte edge = (byte)(255f * Mathf.Clamp01(Mathf.Min(f, 1f - f) * 6f));
				auroraColors[i * 2] = auroraColors[i * 2 + 1] = new Color32(255, 255, 255, edge);
			}
			for (int i = 0; i < AuroraSegments; i++)
			{
				int v = i * 2, t = i * 6;
				triangles[t] = v;
				triangles[t + 1] = v + 1;
				triangles[t + 2] = v + 2;
				triangles[t + 3] = v + 2;
				triangles[t + 4] = v + 1;
				triangles[t + 5] = v + 3;
			}
			auroraMesh = new Mesh { name = "Aurora ribbon", vertices = vertices, uv = uvs, colors32 = auroraColors, triangles = triangles };
			auroraMesh.bounds = new Bounds(Vector3.zero, Vector3.one * (AuroraRadius * 3f));
			owned.Add(auroraMesh);
			sourceColors = (Color32[])auroraColors.Clone();

			GameObject ribbon = new GameObject("Aurora");
			ribbon.transform.SetParent(transform, false);
			ribbon.AddComponent<MeshFilter>().sharedMesh = auroraMesh;
			MeshRenderer renderer = ribbon.AddComponent<MeshRenderer>();
			renderer.sharedMaterial = material;
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			renderer.receiveShadows = false;
			aurora = ribbon.transform;
			// Centre the curtain ahead and to the left of the grid, so drivers see it over the start and in the mirror's corner.
			var (_, forward) = path.Sample(0f);
			auroraBearing = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg - 35f;
		}

		private Color32[] sourceColors;

		private void Update()
		{
			try
			{
				TickWall();
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("The Arctic ice wall failed: " + e);
				DropWall();
			}
		}

		private void TickWall()
		{
			if (wall == null || wallDone)
			{
				return;
			}
			if (breakClock < 0f)
			{
				if (!ShouldBreak())
				{
					return;
				}
				breakClock = 0f;
				Mod.Info("The truck burst through the Arctic ice wall.");
				if (crack != null)
				{
					crack.Play();
				}
			}
			float before = breakClock;
			breakClock += Time.deltaTime;
			if (thuds != null)
			{
				for (int i = 0; i < thuds.Length; i++)
				{
					if (before < landTimes[i] && breakClock >= landTimes[i])
					{
						thuds[i].Play();
					}
				}
			}
			for (int i = 0; i < pieces.Length; i++)
			{
				var pose = IceWallPlan.Pose(i, breakClock);
				pieces[i].localPosition = restPositions[i] + new Vector3(pose.Side, pose.Up, pose.Forward);
				pieces[i].localRotation = Quaternion.AngleAxis(pose.Angle, axes[i]) * restRotations[i];
			}
			if (breakClock > IceWallPlan.Lifetime)
			{
				wallDone = true;
				wall.gameObject.SetActive(false);
			}
		}

		/// <summary>The local truck's bumper reaching the wall, or the time it would take, where this machine has no chase.</summary>
		private bool ShouldBreak()
		{
			float truck = BossChase.TruckDistance;
			if (!float.IsNaN(truck))
			{
				return truck >= IceWallPlan.BreakDistance;
			}
			if (manager == null || !manager.raceStarted)
			{
				return false;
			}
			if (greenClock < 0f)
			{
				greenClock = 0f;
			}
			greenClock += Time.deltaTime;
			return greenClock >= IceWallPlan.BreakDelay;
		}

		private void LateUpdate()
		{
			if (aurora == null)
			{
				return;
			}
			Camera view = Camera.main;
			if (view == null)
			{
				return;
			}
			Vector3 eye = view.transform.position;
			aurora.SetPositionAndRotation(new Vector3(eye.x, eye.y, eye.z), Quaternion.Euler(0f, auroraBearing, 0f));
			float x = transform.InverseTransformPoint(eye).x;
			float strength = Mathf.Max(Mathf.InverseLerp(ArcticEastNone, ArcticEastFull, x), Mathf.InverseLerp(ExitWestNone, ExitWestFull, x));
			// A slow breath in brightness, as real aurora curtains swell and fade.
			strength *= 0.8f + 0.2f * Mathf.Sin(Time.time * 0.35f);
			byte alpha = (byte)Mathf.RoundToInt(255f * strength);
			if (alpha == shownAlpha)
			{
				return;
			}
			shownAlpha = alpha;
			aurora.gameObject.SetActive(alpha > 0);
			for (int i = 0; i < auroraColors.Length; i++)
			{
				auroraColors[i].a = (byte)(sourceColors[i].a * alpha / 255);
			}
			auroraMesh.colors32 = auroraColors;
		}

		private void DropWall()
		{
			wallDone = true;
			if (wall != null)
			{
				wall.gameObject.SetActive(false);
				Object.Destroy(wall.gameObject);
				wall = null;
			}
		}

		private void OnDestroy()
		{
			foreach (Object resource in owned)
			{
				Object.Destroy(resource);
			}
		}
	}
}
