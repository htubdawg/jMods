using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Draws Santa's resupply and the ice that follows the rig during its last fight.</summary>
	internal sealed class TruckFinaleScene : MonoBehaviour
	{
		private const float IceStep = 4f;
		private const float IceMaxJoin = 18f;
		private const float IceHeight = 0.07f;
		private const float IceReach = IceMaxJoin + TruckFinaleRules.IceMaxHalfWidth;
		private readonly List<Transform> gifts = new List<Transform>(2 * TruckFinaleRules.GiftsPerWave);
		private Material giftWrap, giftRibbon;
		private readonly List<IceSample> trail = new List<IceSample>(128);
		private readonly List<Vector3> vertices = new List<Vector3>(512);
		private readonly List<int> indices = new List<int>(768);
		private ChasePath path;
		private TruckIceSurface iceSurface;
		private SleighRig sleigh;
		private AudioSource bells;
		private Mesh cube, ice;
		private float lastIceDistance;
		private bool hasIce, iceDirty;
		private float newestIce = float.NegativeInfinity;

		private struct IceSample
		{
			internal TruckIcePoint Point;
			internal Vector2[] Patch;
		}

		internal void Build(ChasePath route, string folder, Shader shader, ChaseEffects effects, TestRoute.Surface road)
		{
			path = route;
			iceSurface = new TruckIceSurface(road);
			cube = WorkshopProps.UnitCube();
			giftWrap = effects.Paint(shader, new Color(0.10f, 0.53f, 0.30f), 0.35f);
			giftRibbon = effects.Paint(shader, new Color(1f, 0.69f, 0.14f), 1.2f);
			for (int i = 0; i < TruckFinaleRules.GiftsPerWave; i++) AddGift();
			BuildSleigh(folder, shader);

			ice = new Mesh { name = "Truck ice trail" };
			ice.MarkDynamic();
			gameObject.AddComponent<MeshFilter>().sharedMesh = ice;
			var renderer = gameObject.AddComponent<MeshRenderer>();
			renderer.sharedMaterial = effects.Paint(shader, new Color(0.35f, 0.70f, 0.87f), 0.75f);
			renderer.shadowCastingMode = ShadowCastingMode.Off;
		}

		private void AddGift()
		{
			Transform present = new GameObject("Santa's ammo present").transform;
			present.SetParent(transform, false);
			WorkshopProps.Cube(present, cube, giftWrap, Vector3.zero, new Vector3(3.3f, 2.4f, 3.1f));
			WorkshopProps.Cube(present, cube, giftRibbon, Vector3.zero, new Vector3(0.48f, 2.46f, 3.16f));
			WorkshopProps.Cube(present, cube, giftRibbon, Vector3.zero, new Vector3(3.36f, 2.46f, 0.48f));
			gifts.Add(present);
			present.gameObject.SetActive(false);
		}

		private void BuildSleigh(string folder, Shader shader)
		{
			try
			{
				sleigh = SleighRig.Create(transform, folder, shader);
			}
			catch (System.Exception error)
			{
				Mod.Log.LogWarning("Santa's sleigh could not load for the truck fight. " + error);
				return;
			}
			Light glow = sleigh.Nose.gameObject.AddComponent<Light>();
			glow.type = LightType.Point;
			glow.color = new Color(1f, 0.18f, 0.1f);
			glow.range = 30f;
			glow.intensity = 2f;
			bells = sleigh.gameObject.AddComponent<AudioSource>();
			bells.clip = sleigh.Bells;
			bells.outputAudioMixerGroup = SoundController.AmbientGroup;
			bells.spatialBlend = 1f;
			bells.dopplerLevel = 0f;
			bells.minDistance = 50f;
			bells.maxDistance = 550f;
			bells.loop = true;
			bells.playOnAwake = false;
			sleigh.gameObject.SetActive(false);
		}

		internal void Resupply(BossBrain brain)
		{
			float age = brain.FinaleAge;
			var waves = brain.ResupplyWaves;
			ResupplyWave latest = waves.Count > 0 ? waves[waves.Count - 1] : default;
			float flightAge = age - latest.DroppedAt;
			bool flying = sleigh != null && brain.TruckTarget && waves.Count > 0 && flightAge < TruckFinaleRules.FlightTime;
			if (flying)
			{
				var road = path.Sample(TruckFinaleRules.FlightDistance(brain.GiftMark(latest.Index), flightAge));
				float y = TruckFinaleRules.FlightHeight(flightAge);
				const float LookAhead = 0.1f;
				sleigh.transform.SetPositionAndRotation(road.Point + Vector3.up * y,
					Quaternion.LookRotation(road.Forward + Vector3.up * (TruckFinaleRules.FlightHeight(flightAge + LookAhead) - y) /
						(TruckFinaleRules.SleighSpeed * LookAhead)));
				if (!sleigh.gameObject.activeSelf)
				{
					sleigh.gameObject.SetActive(true);
					bells.Play();
				}
				sleigh.Pose(flightAge);
			}
			else if (sleigh != null && sleigh.gameObject.activeSelf)
			{
				sleigh.gameObject.SetActive(false);
			}

			int used = 0;
			foreach (ResupplyWave wave in waves)
			{
				float giftAge = age - wave.DroppedAt;
				if (!brain.TruckTarget || giftAge > TruckFinaleRules.GiftFallTime + TruckFinaleRules.GiftLife) continue;
				for (int lane = 0; lane < TruckFinaleRules.GiftsPerWave; lane++)
				{
					if (wave.GiftTaken(lane)) continue;
					if (used == gifts.Count) AddGift();
					Transform gift = gifts[used++];
					float fall = Mathf.Clamp01(giftAge / TruckFinaleRules.GiftFallTime);
					float height = Mathf.Lerp(TruckFinaleRules.FlightHeight(0f) - 1f, 1.24f, fall * fall);
					var road = path.Sample(brain.GiftMark(wave.Index) - TruckFinaleRules.GiftLead * (1f - fall), TruckFinaleRules.GiftLane(lane) * fall);
					gift.SetPositionAndRotation(road.Point + Vector3.up * height,
						Quaternion.LookRotation(road.Forward) * Quaternion.Euler(0f, 45f + 120f * fall, 30f * Mathf.Sin(fall * Mathf.PI)));
					if (!gift.gameObject.activeSelf) gift.gameObject.SetActive(true);
				}
			}
			for (int i = used; i < gifts.Count; i++)
			{
				if (gifts[i].gameObject.activeSelf) gifts[i].gameObject.SetActive(false);
			}
		}

		internal bool NearGift(BossBrain brain, int gift, Vector3 car, float range)
		{
			if (!brain.TruckTarget || !brain.TryGiftWave(gift, out ResupplyWave wave) || wave.GiftTaken(gift))
			{
				return false;
			}
			float age = brain.FinaleAge - wave.DroppedAt;
			if (age < TruckFinaleRules.GiftFallTime || age > TruckFinaleRules.GiftFallTime + TruckFinaleRules.GiftLife)
			{
				return false;
			}
			return (car - path.Sample(brain.GiftMark(wave.Index), TruckFinaleRules.GiftLane(gift)).Point).sqrMagnitude <= range * range;
		}

		internal TruckIcePoint[] CaptureIce()
		{
			int count = Mathf.Min(trail.Count, BossRoom.TruckIceHistory);
			if (count == 0)
			{
				return System.Array.Empty<TruckIcePoint>();
			}
			var points = new TruckIcePoint[count];
			for (int i = 0; i < count; i++)
			{
				points[i] = trail[trail.Count - count + i].Point;
			}
			return points;
		}

		internal void FollowIce(TruckIcePoint[] points)
		{
			foreach (TruckIcePoint point in points)
			{
				if (point.At > newestIce)
				{
					AddIce(point);
					newestIce = point.At;
				}
			}
		}

		internal void Ice(BossBrain brain, BossTruck truck, float clock, bool authority)
		{
			while (trail.Count > 0 && clock - trail[0].Point.At > TruckFinaleRules.IceLife)
			{
				trail.RemoveAt(0);
				iceDirty = true;
			}
			if (authority && brain.TruckTarget && (!hasIce || brain.Distance - lastIceDistance >= IceStep))
			{
				Vector3 right = Vector3.Cross(Vector3.up, truck.HitFrame.forward).normalized;
				Vector3 center = truck.RearPoint;
				AddIce(new TruckIcePoint(clock, center.x, center.z, right.x, right.z, TruckFinaleRules.IceHalfWidth(brain.FinaleAge)));
				lastIceDistance = brain.Distance;
				hasIce = true;
			}
			if (iceDirty)
			{
				DrawIce();
				iceDirty = false;
			}
		}

		private void AddIce(TruckIcePoint point)
		{
			Vector2[] patch = System.Array.Empty<Vector2>();
			if (trail.Count > 0)
			{
				TruckIcePoint prior = trail[trail.Count - 1].Point;
				Vector2 a = new Vector2(prior.X, prior.Z);
				Vector2 b = new Vector2(point.X, point.Z);
				if ((b - a).sqrMagnitude is >= 0.01f and <= IceMaxJoin * IceMaxJoin)
				{
					Vector2 sideA = new Vector2(prior.RightX, prior.RightZ) * prior.HalfWidth;
					Vector2 sideB = new Vector2(point.RightX, point.RightZ) * point.HalfWidth;
					patch = iceSurface.ClipStrip(a - sideA, a + sideA, b - sideB, b + sideB);
				}
			}
			trail.Add(new IceSample { Point = point, Patch = patch });
			iceDirty = true;
		}

		private void DrawIce()
		{
			vertices.Clear();
			indices.Clear();
			for (int i = 1; i < trail.Count; i++)
			{
				foreach (Vector2 point in trail[i].Patch)
				{
					indices.Add(vertices.Count);
					vertices.Add(transform.InverseTransformPoint(new Vector3(point.x, IceHeight, point.y)));
				}
			}
			ice.Clear();
			ice.SetVertices(vertices);
			ice.SetTriangles(indices, 0);
			ice.RecalculateNormals();
		}

		internal bool OnIce(Vector3 car)
		{
			if (car.y > 3f) return false;
			Vector2 point = TruckIceSurface.Ground(car);
			for (int i = 1; i < trail.Count; i++)
			{
				IceSample sample = trail[i];
				Vector2 center = new Vector2(sample.Point.X, sample.Point.Z);
				if ((point - center).sqrMagnitude <= IceReach * IceReach && TruckIceSurface.Covers(point, sample.Patch))
				{
					return true;
				}
			}
			return false;
		}

		private void OnDestroy()
		{
			Object.Destroy(cube);
			Object.Destroy(ice);
		}
	}
}
