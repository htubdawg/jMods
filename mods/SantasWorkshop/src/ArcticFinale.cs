using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// The Arctic exit's reward: the North Pole train runs in and stands at the station as the local driver reaches the finish.
	/// Each machine plays it for its own driver using <see cref="FinaleTimeline"/>.
	/// </summary>
	internal sealed class ArcticFinale : MonoBehaviour
	{
		private const float CheckInterval = 0.2f;
		private const float ChuffVolume = 0.32f;
		private readonly List<Object> owned = new List<Object>();
		private TrackManager manager;
		private Transform course;
		private BerkshireConsist train;
		private Transform trainRoot;
		private AudioSource chuff, bell, whistle, sleighBells;
		private SleighRig sleigh;
		private bool joining;
		private float joinAt, arrival, driverAlong, driverLane;
		private Vector3 sleighPoint, sleighVelocity, joinFrom, joinVelocity;
		private ParticleSystem steam;
		private float nextCheck;
		private bool started, stoodWhistled, failed;
		private float clock, approach;

		internal static void Place(Transform course, TrackManager manager, Shader shader, string folder)
		{
			GameObject root = new GameObject("Arctic finale");
			root.transform.SetParent(course, false);
			ArcticFinale finale = root.AddComponent<ArcticFinale>();
			try
			{
				finale.Build(course, manager, shader, folder);
				Mod.Info("Built the Arctic finale. The train waits out of sight.");
			}
			catch (Exception e)
			{
				root.SetActive(false);
				Object.Destroy(root);
				Mod.Log.LogWarning("Could not build the Arctic finale: " + e);
			}
		}

		private void Build(Transform courseRoot, TrackManager trackManager, Shader shader, string folder)
		{
			manager = trackManager;
			course = courseRoot;
			train = BerkshireConsist.Create(transform, shader, FinaleTimeline.Coaches);
			trainRoot = train.Cars[0].parent;
			trainRoot.localRotation = Quaternion.Euler(0f, -90f, 0f);
			PoseTrain(FinaleTimeline.MaxApproach);
			trainRoot.gameObject.SetActive(false);

			string arctic = Path.Combine(folder, "arctic");
			Transform engine = train.Cars[0];
			chuff = Speaker(engine, SleighAssets.ReadPcm(Path.Combine(arctic, "train-chuff.wav"), "Train chuff", owned), true, ChuffVolume);
			bell = Speaker(engine, SleighAssets.ReadPcm(Path.Combine(arctic, "train-bell.wav"), "Train bell", owned), true, 0.24f);
			whistle = Speaker(engine, SleighAssets.ReadPcm(Path.Combine(arctic, "train-whistle.wav"), "Train whistle", owned), false, 0.4f);
			steam = Steam(train.SteamOutlet, Path.Combine(arctic, "steam.png"), shader);
			try
			{
				sleigh = SleighRig.Create(transform, folder, shader);
				sleighBells = Speaker(sleigh.transform, sleigh.Bells, true, 0.85f);
				sleighBells.outputAudioMixerGroup = SoundController.AmbientGroup;
				sleighBells.minDistance = 45f;
				sleighBells.maxDistance = 450f;
				sleigh.gameObject.SetActive(false);
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("Could not build Santa's Arctic flyovers: " + e);
			}
		}

		private AudioSource Speaker(Transform parent, AudioClip clip, bool loop, float volume)
		{
			AudioSource source = parent.gameObject.AddComponent<AudioSource>();
			source.clip = clip;
			source.loop = loop;
			source.volume = volume;
			source.playOnAwake = false;
			source.spatialBlend = 1f;
			source.rolloffMode = AudioRolloffMode.Linear;
			source.minDistance = 40f;
			source.maxDistance = 1800f;
			source.dopplerLevel = 0f;
			return source;
		}

		/// <summary>Pixel steam puffs from the shipped three-frame sheet, on the see-through sprite shader the game keeps.</summary>
		private ParticleSystem Steam(Transform outlet, string sheet, Shader fallback)
		{
			Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "Train steam", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
			owned.Add(texture);
			if (!ImageConversion.LoadImage(texture, File.ReadAllBytes(sheet), true))
			{
				throw new InvalidDataException("Could not load " + sheet);
			}
			Shader sprite = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
			Material material = new Material(sprite != null ? sprite : fallback) { name = "Train steam", mainTexture = texture };
			owned.Add(material);
			if (material.HasProperty("_BaseMap"))
			{
				material.SetTexture("_BaseMap", texture);
			}

			GameObject emitter = new GameObject("Train steam");
			emitter.transform.SetParent(outlet, false);
			emitter.SetActive(false);
			ParticleSystem particles = emitter.AddComponent<ParticleSystem>();
			var main = particles.main;
			main.playOnAwake = false;
			main.loop = true;
			main.simulationSpace = ParticleSystemSimulationSpace.World;
			main.startSpeed = new ParticleSystem.MinMaxCurve(6f, 11f);
			main.startLifetime = new ParticleSystem.MinMaxCurve(1.8f, 2.8f);
			main.startSize = new ParticleSystem.MinMaxCurve(5f, 9f);
			main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
			main.gravityModifier = -0.15f;
			main.maxParticles = 160;
			var shape = particles.shape;
			shape.shapeType = ParticleSystemShapeType.Cone;
			shape.angle = 12f;
			shape.radius = 0.6f;
			emitter.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
			var sheetFrames = particles.textureSheetAnimation;
			sheetFrames.enabled = true;
			sheetFrames.numTilesX = 3;
			sheetFrames.numTilesY = 1;
			sheetFrames.startFrame = new ParticleSystem.MinMaxCurve(0f, 2.99f);
			sheetFrames.frameOverTime = new ParticleSystem.MinMaxCurve(0f);
			var grow = particles.sizeOverLifetime;
			grow.enabled = true;
			grow.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, .5f), new Keyframe(1f, 1.6f)));
			var fade = particles.colorOverLifetime;
			fade.enabled = true;
			var gradient = new Gradient();
			gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(.75f, .8f, .9f), 1f) },
				new[] { new GradientAlphaKey(.9f, 0f), new GradientAlphaKey(.7f, .6f), new GradientAlphaKey(0f, 1f) });
			fade.color = gradient;
			var renderer = emitter.GetComponent<ParticleSystemRenderer>();
			renderer.renderMode = ParticleSystemRenderMode.Billboard;
			renderer.sharedMaterial = material;
			renderer.shadowCastingMode = ShadowCastingMode.Off;
			emitter.SetActive(true);
			return particles;
		}

		private void PoseTrain(float remaining)
		{
			trainRoot.localPosition = new Vector3(FinaleTimeline.StopX + remaining, FinaleTimeline.RailheadHeight, FinaleTimeline.RailZ);
		}

		private void Update()
		{
			if (failed)
			{
				return;
			}
			try
			{
				if (!started)
				{
					Watch();
				}
				else
				{
					Play(Time.deltaTime);
				}
			}
			catch (Exception e)
			{
				failed = true;
				Mod.Log.LogWarning("Santa's Workshop stopped the Arctic finale: " + e);
				gameObject.SetActive(false);
			}
		}

		/// <summary>Starts once the local driver is committed to the finish on the exit road and the Yeti didn't get away.</summary>
		private void Watch()
		{
			if (Time.time < nextCheck || manager == null || !manager.raceStarted || manager.playerCarController == null)
			{
				return;
			}
			nextCheck = Time.time + CheckInterval;
			Vector3 local = course.InverseTransformPoint(manager.playerCarController.transform.position);
			if (local.x < CourseLayout.FinishX - 2600f || !BossChase.FinaleAllowed)
			{
				return;
			}
			CourseLeg exit = CourseLayout.Legs[CourseLayout.Exit];
			var (along, error) = exit.Nearest(local.x, local.z, 0f, CourseLayout.FinishLocal);
			float triggerWidth = TestRoute.HalfWidth + 20f;
			if (along < FinaleTimeline.TriggerLocal || error > triggerWidth * triggerWidth)
			{
				return;
			}
			Rigidbody body = manager.playerCarController.rb;
			float speed = body == null ? 0f : Vector3.ProjectOnPlane(body.linearVelocity, Vector3.up).magnitude;
			float stopTime = FinaleTimeline.StopTime(CourseLayout.FinishLocal - along, speed);
			if (sleigh != null)
			{
				stopTime = Mathf.Max(stopTime, FinaleTimeline.FlyoverDuration + 5.2f);
			}
			approach = FinaleTimeline.Approach(stopTime);
			arrival = FinaleTimeline.Arrival(approach);
			joinAt = FinaleTimeline.EscortJoin(arrival);
			driverAlong = along;
			driverLane = DriverLane(exit, along, local);
			started = true;
			clock = 0f;
			trainRoot.gameObject.SetActive(true);
			PoseTrain(approach);
			chuff.Play();
			whistle.Play();
			steam.Play();
			Mod.Info($"Arctic finale: the train starts {approach:0} units out and stands in {arrival:0.0} s.");
		}

		private void Play(float dt)
		{
			clock += dt;
			var (remaining, speed) = FinaleTimeline.Train(approach, clock);
			PoseTrain(remaining);
			train.TurnWheels(approach - remaining);
			// The recorded cycle is one driver turn at a walk; following the wheels exactly would chirp, so it only quickens.
			chuff.pitch = Mathf.Lerp(.55f, 1.5f, speed / FinaleTimeline.CruiseSpeed);
			chuff.volume = Mathf.Lerp(chuff.volume, speed > 1f ? ChuffVolume : 0f, dt * 2f);
			var emission = steam.emission;
			emission.rateOverTime = speed > 1f ? 8f + speed * 0.2f : 3f;
			if (speed < 25f && speed > 0f && !bell.isPlaying)
			{
				bell.Play();
			}
			if (speed <= 0f && !stoodWhistled)
			{
				stoodWhistled = true;
				whistle.Play();
				bell.loop = false;
			}
			if (sleigh != null && manager.playerCarController != null)
			{
				PlaySleigh(dt, remaining, speed);
			}
		}

		private void PlaySleigh(float dt, float remaining, float speed)
		{
			Vector3 point;
			Vector3 facing;
			if (clock <= FinaleTimeline.FlyoverDuration)
			{
				CourseLeg exit = CourseLayout.Legs[CourseLayout.Exit];
				Vector3 local = course.InverseTransformPoint(manager.playerCarController.transform.position);
				var (along, error) = exit.Nearest(local.x, local.z, Mathf.Max(0f, driverAlong - 95f),
					Mathf.Min(exit.Length, driverAlong + 150f));
				if (error < TestRoute.HalfWidth * TestRoute.HalfWidth)
				{
					driverAlong = Mathf.MoveTowards(driverAlong, along, 165f * dt);
					driverLane = Mathf.MoveTowards(driverLane, DriverLane(exit, along, local), 22f * dt);
				}
				var pass = FinaleTimeline.Flyover(clock);
				var road = ChasePath.OnLeg(CourseLayout.Exit, driverAlong + pass.Ahead, driverLane + pass.Across);
				point = road.Point + Vector3.up * pass.Height;
				facing = sleigh.gameObject.activeSelf ? (point - sleighPoint) / Mathf.Max(0.001f, dt) : road.Forward;
				sleighVelocity = Vector3.ClampMagnitude(facing, 230f);
			}
			else if (clock < joinAt)
			{
				if (!joining)
				{
					joining = true;
					joinFrom = sleighPoint;
					joinVelocity = sleighVelocity;
				}
				var meet = FinaleTimeline.Train(approach, joinAt);
				var end = FinaleTimeline.Escort(meet.Remaining);
				Vector3 target = new Vector3(end.X, end.Y, end.Z);
				float duration = joinAt - FinaleTimeline.FlyoverDuration;
				float t = Mathf.Clamp01((clock - FinaleTimeline.FlyoverDuration) / duration);
				// Match the final pass's velocity at departure and the locomotive's at pickup.
				Vector3 a = joinFrom + joinVelocity * (duration / 3f);
				Vector3 b = target + Vector3.right * (meet.Speed * duration / 3f);
				Vector3 middle = Vector3.Lerp(a, b, t);
				Vector3 left = Vector3.Lerp(Vector3.Lerp(joinFrom, a, t), middle, t);
				Vector3 right = Vector3.Lerp(middle, Vector3.Lerp(b, target, t), t);
				point = Vector3.Lerp(left, right, t);
				facing = right - left;
			}
			else
			{
				var escort = FinaleTimeline.Escort(remaining);
				float depart = Mathf.Max(0f, clock - arrival - FinaleTimeline.SleighLag);
				if (depart >= 8f)
				{
					sleigh.gameObject.SetActive(false);
					return;
				}
				point = new Vector3(escort.X - 5f * depart * depart, escort.Y + 2.8f * depart * depart, escort.Z);
				facing = new Vector3(-Mathf.Max(1f, speed) - 10f * depart, 5.6f * depart, 0f);
			}

			sleighPoint = point;
			sleigh.transform.localPosition = point;
			if (facing.sqrMagnitude > 0.01f)
			{
				Quaternion heading = Quaternion.LookRotation(facing);
				sleigh.transform.localRotation = sleigh.gameObject.activeSelf
					? Quaternion.RotateTowards(sleigh.transform.localRotation, heading, 150f * dt) : heading;
			}
			if (!sleigh.gameObject.activeSelf)
			{
				sleigh.gameObject.SetActive(true);
				sleighBells.Play();
			}
			sleigh.Pose(clock);
		}

		private static float DriverLane(CourseLeg exit, float along, Vector3 position)
		{
			var road = ChasePath.OnLeg(CourseLayout.Exit, Mathf.Clamp(along, 0f, exit.Length));
			return Mathf.Clamp(Vector3.Dot(position - road.Point, Vector3.Cross(Vector3.up, road.Forward)),
				-TestRoute.HalfWidth, TestRoute.HalfWidth);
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
