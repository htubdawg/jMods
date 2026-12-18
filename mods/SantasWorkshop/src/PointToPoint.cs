using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Adapts Stadium's race and AI systems to the Workshop's separate start and finish.</summary>
	internal sealed class PointToPoint : MonoBehaviour
	{
		internal ChasePath Path { get; set; }
		private readonly Dictionary<GameObject, Vector3> lastPosition = new Dictionary<GameObject, Vector3>();
		// Loops repeat their road every lap, so each car is projected near its own last distance.
		private readonly Dictionary<GameObject, float> lastDistance = new Dictionary<GameObject, float>();
		// Leaderboard percentage scale before the finish is known: roughly one lap of each loop plus the roads.
		private const float NominalRoute = 34000f;

		internal bool TryDistance(GameObject car, out float distance) => lastDistance.TryGetValue(car, out distance);

		internal void Relocated(GameObject car, float distance)
		{
			lastDistance[car] = distance;
			lastPosition.Remove(car);
		}

		[HarmonyPatch(typeof(PathManager), nameof(PathManager.SampleCatmullRom))]
		private static class OpenSpline
		{
			private static bool Prefix(PathManager __instance, int ___samplesPerSegment)
			{
				if (!__instance.TryGetComponent<PointToPoint>(out _))
				{
					return true;
				}
				Transform[] controls = __instance.controlPoints;
				var points = new Vector3[controls.Length];
				for (int i = 0; i < points.Length; i++)
				{
					points[i] = controls[i].position;
				}
				__instance.sampledPoints = TestRoute.SampleOpen(points, ___samplesPerSegment);
				return false;
			}
		}

		[HarmonyPatch(typeof(PathManager), "SampleControlPoints")]
		private static class OpenDistance
		{
			private static void Postfix(PathManager __instance)
			{
				if (!__instance.TryGetComponent<PointToPoint>(out _) || __instance.sampledPoints.Count < 2)
				{
					return;
				}
				int last = __instance.sampledPoints.Count - 1;
				__instance.trackLength = __instance.segmentLengths[last];
				// Both ends are straight. Reuse the adjacent widths so the stock wrap cannot flip their normals.
				__instance.trackWidths[0] = __instance.trackWidths[1];
				__instance.trackWidths[last] = __instance.trackWidths[last - 1];
			}
		}

		[HarmonyPatch(typeof(PathManager), "BuildGeometry")]
		private static class OpenGeometry
		{
			private static void Postfix(PathManager __instance, List<PathManager.SampleGeometry> __result)
			{
				if (__instance.TryGetComponent<PointToPoint>(out _) && __result.Count >= 2)
				{
					int last = __result.Count - 1;
					__result[0] = __result[1];
					__result[last] = __result[last - 1];
				}
			}
		}

		[HarmonyPatch(typeof(LapManager), "GetCarProjectedPoint")]
		private static class StageProgress
		{
			private static bool Prefix(LapManager __instance, GameObject car,
				Dictionary<GameObject, LapManager.LeaderboardEntry> ___leaderboard)
			{
				PointToPoint route = Track.RouteFor(__instance);
				if (route == null)
				{
					return true;
				}
				if (!___leaderboard.TryGetValue(car, out var entry) || entry.isFinished)
				{
					return false;
				}

				Vector3 position = car.transform.position;
				float distance = route.lastDistance.TryGetValue(car, out float near)
					? route.Path.Project(position, near) : route.Path.Project(position, 0f);
				route.lastDistance[car] = distance;
				float finish = route.Path.Finish;
				bool racing = __instance.raceStarted;
				bool crossed = route.lastPosition.TryGetValue(car, out Vector3 before) && TestRoute.CrossedFinish(before, position);
				route.lastPosition[car] = position;
				entry.projectedPoint = route.Path.Sample(distance).Point;
				entry.totalDistance = Math.Min(distance, finish);
				entry.lapProgress = Mathf.Clamp01(distance / (float.IsInfinity(finish) ? NominalRoute : finish)) * 100f;
				entry.justStarted = !racing || distance < 0f;
				entry.currentLap = 0;
				entry.lapTime += Time.deltaTime;
				if (racing)
				{
					entry.totalTime += Time.deltaTime;
					if (crossed)
					{
						entry.isFinished = true;
						entry.currentLap = __instance.maxLaps;
						route.lastPosition.Remove(car);
					}
				}
				___leaderboard[car] = entry;
				return false;
			}
		}

		[HarmonyPatch(typeof(EnemyController), "FixedUpdate")]
		private static class BrakeAfterFinish
		{
			private static bool Prefix(EnemyController __instance)
			{
				if (!__instance.alive || !__instance.canMove || __instance.transform.position.x < TestRoute.FinishX + 80f ||
					__instance.trackManager == null || Track.RouteFor(__instance.trackManager.lapManager) == null)
				{
					return true;
				}
				// The runoff lets drivers clear the stripe before stopping, well before stock lookahead could wrap.
				CarControllerNew car = __instance.carController;
				car.steeringAngleDeg = 0f;
				car.engineAccel = 0f;
				car.brakeAccel = car.carStats.brakeDeccel;
				return false;
			}
		}
	}
}
