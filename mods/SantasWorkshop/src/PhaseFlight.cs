using System;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>A car's own path, with distance-based pacing and a common arrival time.</summary>
	internal sealed class PhaseFlight
	{
		private const int CurveSteps = 256;
		private const float RampTime = 1.15f;
		private const float CrossingRadius = 14f, BodyClearance = 6.5f, ClearanceRamp = 0.65f;
		internal const float TurnRate = 55f;
		private static readonly float[] Detours = { -65f, 65f, -115f, 115f };

		private readonly Vector3[] curve = new Vector3[CurveSteps + 1];
		private readonly Vector3[] tangent = new Vector3[CurveSteps + 1];
		private readonly float[] arc = new float[CurveSteps + 1];
		private readonly float duration, takeoffHeight, cruiseHeight;
		private readonly float startSpeed, turnSpeed, turnTime, turnRamp, turnDistance, startRamp, endRamp, cruiseSpeed;
		private float[] clearance;
		private readonly TowRules.FlightPickup pickup;
		private readonly Vector3 end, endForward;

		internal PhaseFlight(TowRules.FlightPickup pickup, Vector3 end, Vector3 endForward, float duration, float detour = 0f)
		{
			this.pickup = pickup;
			this.end = end;
			this.endForward = endForward;
			this.duration = duration;
			takeoffHeight = pickup.Y;
			Vector3 origin = new Vector3(pickup.X, 0f, pickup.Z);
			Vector3 heading = new Vector3(pickup.ForwardX, 0f, pickup.ForwardZ).normalized;
			Vector3 towards = (end - origin).normalized;
			if (heading.sqrMagnitude < 0.5f)
			{
				heading = endForward;
			}
			float span = Vector3.Distance(origin, end);
			cruiseHeight = Mathf.Lerp(18f, TowRules.AirClearance, Mathf.Clamp01(span / 420f));
			float departure = Mathf.Clamp(span * 0.18f, 45f, 210f);
			float approach = Mathf.Clamp(span * 0.16f, 35f, 150f);
			Vector3 right = Vector3.Cross(Vector3.up, heading);
			float side = Vector3.Dot(towards, right) < -0.02f ? -1f : 1f;
			float turn = Mathf.Clamp01((-Vector3.Dot(heading, towards) - 0.12f) / 0.8f);
			Vector3 middle = Vector3.Lerp(origin, end, 0.36f) + right * (side * turn * departure * 2.5f) +
				Vector3.Cross(Vector3.up, towards) * detour;

			// Give a car facing away room to turn before the curve starts drawing it towards the destination.
			Vector3 leave = origin + heading * departure;
			Vector3 bend = Vector3.Lerp(leave, middle, 0.35f * (1f - turn)) + right * (side * turn * departure * 1.75f);
			var controls = new[]
			{
				origin, origin + heading * (departure * 0.45f), leave, bend,
				middle, end - endForward * approach, end - endForward * (approach * 0.45f), end,
			};
			var work = new Vector3[controls.Length];
			for (int i = 0; i <= CurveSteps; i++)
			{
				Array.Copy(controls, work, controls.Length);
				float t = i / (float)CurveSteps;
				for (int level = controls.Length - 1; level > 1; level--)
				{
					for (int j = 0; j < level; j++)
					{
						work[j] = Vector3.LerpUnclamped(work[j], work[j + 1], t);
					}
				}
				curve[i] = Vector3.LerpUnclamped(work[0], work[1], t);
				tangent[i] = (work[1] - work[0]).normalized;
				if (i > 0)
				{
					float length = Vector3.Distance(curve[i - 1], curve[i]);
					// Budget time for the turn as well as the distance. A tight turn consumes more of the clock.
					float turnCost = Vector3.Distance(tangent[i - 1], tangent[i]) * (430f * Ease(i / 6f));
					arc[i] = arc[i - 1] + Mathf.Sqrt(length * length + turnCost * turnCost);
				}
			}
			// The speed law operates on the weighted distance. Match the physical velocity of the first segment.
			startSpeed = pickup.Speed * arc[1] / Math.Max(0.01f, Vector3.Distance(curve[0], curve[1]));
			if (Vector3.Dot(heading, towards) < 0.88f)
			{
				// Find the first part of the curve aimed towards the crossing. Travel that part near pickup speed.
				int turnEnd = 1;
				while (turnEnd < CurveSteps * 0.45f &&
					Vector3.Dot(tangent[turnEnd], towards) < 0.9f)
				{
					turnEnd++;
				}
				turnDistance = arc[turnEnd];
				turnTime = Math.Min(duration * 0.55f, turnDistance / Math.Max(48f, startSpeed));
				turnRamp = Math.Min(0.45f, turnTime * 0.6f);
				turnSpeed = (turnDistance - 0.5f * startSpeed * turnRamp) / (turnTime - 0.5f * turnRamp);
			}
			else
			{
				turnSpeed = startSpeed;
			}
			float crossingTime = duration - turnTime;
			startRamp = Math.Min(RampTime, Math.Min(crossingTime * 0.32f,
				(arc[CurveSteps] - turnDistance) / Math.Max(1f, turnSpeed)));
			endRamp = Math.Min(1.5f, crossingTime * 0.35f);
			cruiseSpeed = (arc[CurveSteps] - turnDistance - 0.5f * turnSpeed * startRamp) /
				(crossingTime - 0.5f * (startRamp + endRamp));
		}

		private static float Ease(float t)
		{
			t = Mathf.Clamp01(t);
			return t * t * (3f - 2f * t);
		}

		private float DistanceAt(float age)
		{
			if (age < turnRamp)
			{
				return startSpeed * age + (turnSpeed - startSpeed) * turnRamp * TowRules.SmoothRampDistance(age / turnRamp);
			}
			if (age < turnTime)
			{
				return turnSpeed * age + 0.5f * (startSpeed - turnSpeed) * turnRamp;
			}
			float crossing = age - turnTime;
			if (crossing < startRamp)
			{
				return turnDistance + turnSpeed * crossing + (cruiseSpeed - turnSpeed) * startRamp * TowRules.SmoothRampDistance(crossing / startRamp);
			}
			float remaining = duration - age;
			if (remaining < endRamp)
			{
				return arc[CurveSteps] - cruiseSpeed * endRamp * TowRules.SmoothRampDistance(remaining / endRamp);
			}
			return turnDistance + cruiseSpeed * crossing + 0.5f * (turnSpeed - cruiseSpeed) * startRamp;
		}

		private Vector3 Position(float age, out Vector3 forward)
		{
			age = Mathf.Clamp(age, 0f, duration);
			float distance = DistanceAt(age);
			int index = Array.BinarySearch(arc, distance);
			int next = Mathf.Clamp(index < 0 ? ~index : index, 1, CurveSteps);
			float t = Mathf.InverseLerp(arc[next - 1], arc[next], distance);
			Vector3 point = Vector3.Lerp(curve[next - 1], curve[next], t);
			forward = Vector3.Lerp(tangent[next - 1], tangent[next], t).normalized;
			float dx = point.x - DressingPlan.NorthPoleX, dz = point.z - DressingPlan.NorthPoleZ;
			float monument = 11f * Ease((95f - Mathf.Sqrt(dx * dx + dz * dz)) / 65f);
			float lift = Ease(age / 0.52f);
			float land = Ease((age - duration + endRamp) / endRamp);
			point.y = Mathf.Lerp(Mathf.Lerp(takeoffHeight, cruiseHeight + monument, lift), TowRules.AirApproachHeight, land);
			return point;
		}

		internal (Vector3 Point, Vector3 Forward) Sample(float age)
		{
			Vector3 point = Position(age, out Vector3 forward);
			if (clearance != null)
			{
				float sample = Mathf.Clamp01(age / duration) * (clearance.Length - 1);
				int index = Math.Min((int)sample, clearance.Length - 2);
				point.y += Mathf.Lerp(clearance[index], clearance[index + 1], sample - index);
			}
			return (point, forward);
		}

		/// <summary>Reserve vertical clearance only where two independently paced paths would cross.</summary>
		internal static void Separate(PhaseFlight[] flights, float duration)
		{
			int steps = Math.Max(1, Mathf.CeilToInt(duration * 32f));
			int ramp = Mathf.CeilToInt(ClearanceRamp * steps / duration);
			for (int slot = 1; slot < flights.Length; slot++)
			{
				PhaseFlight flight = flights[slot];
				if (flight == null)
				{
					continue;
				}
				var required = RequiredClearance(flight, flights, slot, steps, out float peak);
				if (peak > BodyClearance * 1.6f)
				{
					// Try a wider curve before stacking another lift on top of several cars.
					foreach (float detour in Detours)
					{
						var alternate = new PhaseFlight(flight.pickup, flight.end, flight.endForward, duration, detour);
						var alternative = RequiredClearance(alternate, flights, slot, steps, out float alternatePeak);
						if (alternatePeak < peak - 0.5f)
						{
							flight = alternate;
							required = alternative;
							peak = alternatePeak;
						}
					}
				}
				flights[slot] = flight;
				flight.clearance = new float[steps + 1];
				for (int i = 1; i < steps; i++)
				{
					for (int j = Math.Max(0, i - ramp); j <= Math.Min(steps, i + ramp); j++)
					{
						float weight = Ease(1f - Math.Abs(i - j) / (float)ramp);
						flight.clearance[i] = Math.Max(flight.clearance[i], required[j] * weight);
					}
					// Real bodies already occupy their initial poses. Splay from there and settle before contact with the road.
					flight.clearance[i] *= Ease(i * duration / steps / 0.2f) * Ease((steps - i) * duration / steps / 0.22f);
				}
			}
		}

		private static float[] RequiredClearance(PhaseFlight flight, PhaseFlight[] flights, int slot, int steps, out float peak)
		{
			float duration = flight.duration;
			peak = 0f;
			float[] required = new float[steps + 1];
			for (int other = 0; other < slot; other++)
			{
				PhaseFlight lower = flights[other];
				if (lower == null)
				{
					continue;
				}
				Vector3 from = flight.Sample(0f).Point, lowerFrom = lower.Sample(0f).Point;
				for (int i = 1; i <= steps; i++)
				{
					float age = duration * i / steps;
					Vector3 to = flight.Sample(age).Point, lowerTo = lower.Sample(age).Point;
					Vector3 a = from - lowerFrom, b = to - lowerTo;
					float bottom = Math.Min(a.y, b.y);
					a.y = b.y = 0f;
					Vector3 delta = b - a;
					float closest = delta.sqrMagnitude > 0.0001f ? Mathf.Clamp01(-Vector3.Dot(a, delta) / delta.sqrMagnitude) : 0f;
					if ((a + delta * closest).sqrMagnitude < CrossingRadius * CrossingRadius && bottom < BodyClearance)
					{
						peak = Math.Max(peak, BodyClearance - bottom);
							required[i - 1] = Math.Max(required[i - 1], BodyClearance - bottom);
						required[i] = Math.Max(required[i], BodyClearance - bottom);
					}
					from = to;
					lowerFrom = lowerTo;
				}
			}
			return required;
		}
	}
}
