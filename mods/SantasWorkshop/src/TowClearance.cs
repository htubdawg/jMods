using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Keeps the visible tow team clear of the moving cars it shares the screen with.</summary>
	internal static class TowClearance
	{
		private const float LookAhead = 0.85f;
		private const float ApproachRoom = 8f;
		private const float Margin = 0.45f;
		private const float SettleSpeed = 14f, ClimbSpeed = 28f, VerticalAcceleration = 90f;
		private const float StretchSpeed = 42f, RetractSpeed = 18f;
		private const float MaxExtraLead = 24f;
		internal const float TeamLead = 20f;

		/// <summary>Follow the tow's rise and turn. Fade the tilt out while the tires approach the runway.</summary>
		internal static (float Pitch, float Bank) FlightTilt(Vector3 step, float yawStep, float level,
			(float Pitch, float Bank) previous, float dt)
		{
			if (level <= 0f)
			{
				return default;
			}
			float run = Mathf.Sqrt(step.x * step.x + step.z * step.z);
			float pitch = Mathf.Atan2(step.y, Mathf.Max(run, 15f * dt)) * Mathf.Rad2Deg;
			float gain = 1f - Mathf.Exp(-8f * dt);
			return (Mathf.Lerp(previous.Pitch, Mathf.Clamp(pitch, -10f, 10f) * level, gain),
				Mathf.Lerp(previous.Bank, Mathf.Clamp(yawStep / dt * 0.25f, -9f, 9f) * level, gain));
		}

		internal static (Vector3 Forward, Vector3 Up, Vector3 Right) FlightBasis(Vector3 horizontal, (float Pitch, float Bank) tilt)
		{
			var right = Vector3.Cross(Vector3.up, horizontal);
			float pitch = tilt.Pitch * Mathf.Deg2Rad, bank = tilt.Bank * Mathf.Deg2Rad;
			var forward = horizontal * Mathf.Cos(pitch) + Vector3.up * Mathf.Sin(pitch);
			var up = Vector3.Cross(forward, right);
			return (forward, up * Mathf.Cos(bank) + right * Mathf.Sin(bank), right * Mathf.Cos(bank) - up * Mathf.Sin(bank));
		}

		internal readonly struct Box
		{
			internal readonly Vector3 Center, Right, Up, Forward;

			/// <param name="right">World direction and half extent of the box's right axis.</param>
			/// <param name="up">World direction and half extent of the box's up axis.</param>
			/// <param name="forward">World direction and half extent of the box's forward axis.</param>
			internal Box(Vector3 center, Vector3 right, Vector3 up, Vector3 forward)
			{
				Center = center;
				Right = right;
				Up = up;
				Forward = forward;
			}

			internal float Radius(Vector3 axis) => Mathf.Abs(Vector3.Dot(Right, axis)) + Mathf.Abs(Vector3.Dot(Up, axis)) +
				Mathf.Abs(Vector3.Dot(Forward, axis));
		}

		internal readonly struct Vehicle
		{
			internal readonly Box Body;
			internal readonly Vector3 Forward, Side, Velocity;

			internal Vehicle(Box body, Vector3 forward, Vector3 velocity)
			{
				Body = body;
				forward.y = 0f;
				Forward = forward.sqrMagnitude > 0.01f ? forward.normalized : Vector3.forward;
				Side = Vector3.Cross(Vector3.up, Forward);
				Velocity = velocity;
			}

			/// <summary>Include the hollow body and overhead space when checking a proposed reset on the ground.</summary>
			internal bool CoversReset(Box car, float endClearance)
			{
				Vector3 offset = car.Center - Body.Center;
				return Mathf.Abs(Vector3.Dot(offset, Side)) <= Body.Radius(Side) + car.Radius(Side) + 1f &&
					Mathf.Abs(Vector3.Dot(offset, Forward)) <= Body.Radius(Forward) + car.Radius(Forward) + endClearance;
			}
		}

		/// <summary>Start climbing before the chassis reaches the wreck and descend once the whole car clears it.</summary>
		internal static float WreckLift(Vector3 point, IReadOnlyList<Vehicle> wreck)
		{
			const float carReach = 9f; // Enclose the chassis and its tilt even when it crosses the rig at an angle.
			const float climbDistance = 46f;
			float lift = 0f;
			foreach (Vehicle part in wreck)
			{
				Vector3 offset = point - part.Body.Center;
				float side = Mathf.Max(0f, Mathf.Abs(Vector3.Dot(offset, part.Side)) - part.Body.Radius(part.Side));
				float along = Mathf.Max(0f, Mathf.Abs(Vector3.Dot(offset, part.Forward)) - part.Body.Radius(part.Forward));
				float gap = Mathf.Sqrt(side * side + along * along);
				float top = part.Body.Center.y + part.Body.Radius(Vector3.up);
				float gain = Mathf.SmoothStep(1f, 0f, (gap - carReach) / climbDistance);
				lift = Mathf.Max(lift, (top + 5f - point.y) * gain);
			}
			return lift;
		}

		internal static Vector3 BuckOffset(int index) => new Vector3(index == 0 ? -2.65f : 2.65f, 0.15f + index * 0.24f, TeamLead + index * 0.4f);

		/// <summary>Enclose both gallop poses, including antlers, at the rig's 3.3 × 1.06 scale.</summary>
		internal static Box Buck(Vector3 root, Vector3 right, Vector3 up, Vector3 forward) =>
			new Box(root + up * 2.5f, right * 1.3f, up * 4f, forward * 4.2f);

		/// <summary>Move the pair forward when it improves the driver's sightline, then lift only as much as traffic needs.</summary>
		internal static (float Lead, float Lift, float LiftSpeed) Place(ReadOnlySpan<(Box Bounds, Vector3 Velocity)> bucks,
			IReadOnlyList<Vehicle> vehicles, Vector3 forward, Vector3 forwardRate, (float Lead, float Lift, float LiftSpeed) previous,
			float dt, bool attached, bool firstFrame = false)
		{
			float minimum = Mathf.Max(0f, previous.Lead - RetractSpeed * dt);
			float maximum = attached ? Mathf.Min(MaxExtraLead, firstFrame ? MaxExtraLead : previous.Lead + StretchSpeed * dt) : minimum;
			float lead = minimum;
			var height = LiftAt(bucks, vehicles, forward, forwardRate, lead, (previous.Lift, previous.LiftSpeed), dt);
			if (height.Lift <= 0f || maximum <= minimum)
			{
				return (lead, height.Lift, height.Speed);
			}
			float best = Sightline(lead, Mathf.Max(height.Lift, height.Target));
			for (int i = 1; i <= 4; i++)
			{
				float candidate = Mathf.Lerp(minimum, maximum, i * 0.25f);
				var needed = LiftAt(bucks, vehicles, forward, forwardRate, candidate, (previous.Lift, previous.LiftSpeed), dt);
				float score = Sightline(candidate, Mathf.Max(needed.Lift, needed.Target));
				if (score < best)
				{
					(lead, height, best) = (candidate, needed, score);
				}
			}
			return (lead, height.Lift, height.Speed);
		}

		// Approximate the elevation of the buck's upper body from the cockpit. Prefer short traces when the view is clear.
		private static float Sightline(float lead, float lift) => (5f + lift) / (TeamLead + lead) + lead * 0.012f;

		private static (float Lift, float Speed, float Target) LiftAt(ReadOnlySpan<(Box Bounds, Vector3 Velocity)> bucks, IReadOnlyList<Vehicle> vehicles,
			Vector3 forward, Vector3 forwardRate, float lead, (float Lift, float Speed) previous, float dt)
		{
			Span<(Box Bounds, Vector3 Velocity)> shifted = stackalloc (Box, Vector3)[bucks.Length];
			for (int i = 0; i < bucks.Length; i++)
			{
				var (buck, velocity) = bucks[i];
				shifted[i] = (new Box(buck.Center + forward * lead, buck.Right, buck.Up, buck.Forward), velocity + forwardRate * lead);
			}
			return VerticalOffset(shifted, vehicles, previous, dt);
		}

		/// <summary>Give both bucks one lift, even when traffic is only in one buck's path.</summary>
		internal static (float Lift, float Speed, float Target) VerticalOffset(ReadOnlySpan<(Box Bounds, Vector3 Velocity)> bucks,
			IReadOnlyList<Vehicle> vehicles, (float Lift, float Speed) previous, float dt)
		{
			float target = 0f;
			foreach (var (buck, velocity) in bucks)
			{
				for (int i = 0; i < vehicles.Count; i++)
				{
					Vehicle car = vehicles[i];
					Vector3 motion = velocity - car.Velocity;
					if (!ContactWindow(buck, car, motion, LookAhead, out float enter, out float exit, ApproachRoom))
					{
						continue;
					}
					var (below, above) = ClearanceInterval(buck, car);
					if (Clip(below - previous.Lift, above, motion.y, ref enter, ref exit))
					{
						float weight = 1f - enter / LookAhead;
						target = Mathf.Max(target, (above - motion.y * enter) * weight * weight * (3f - 2f * weight));
					}
				}
			}
			float difference = target - previous.Lift;
			float targetSpeed = Mathf.Clamp(difference * 11f, -SettleSpeed, ClimbSpeed);
			float speed = Mathf.MoveTowards(previous.Speed, targetSpeed, VerticalAcceleration * dt);
			float offset = Mathf.Max(0f, previous.Lift + speed * dt);
			if (target == 0f && offset < 0.02f)
			{
				offset = speed = 0f;
			}
			// Lifting both bucks can bring either one into a higher car. Each pass clears at least one more overlap.
			for (int pass = 0; pass < bucks.Length * vehicles.Count; pass++)
			{
				float before = offset;
				foreach (var (buck, _) in bucks)
				{
					for (int i = 0; i < vehicles.Count; i++)
					{
						Vehicle car = vehicles[i];
						if (ContactWindow(buck, car, Vector3.zero, 0f, out _, out _))
						{
							var (below, above) = ClearanceInterval(buck, car);
							if (below < offset && offset < above)
							{
								offset = above;
							}
						}
					}
				}
				if (offset == before)
				{
					break;
				}
			}
			return (offset, speed, target);
		}

		private static (float Below, float Above) ClearanceInterval(Box buck, Vehicle car)
		{
			float centerGap = car.Body.Center.y - buck.Center.y;
			float reach = car.Body.Radius(Vector3.up) + buck.Radius(Vector3.up) + Margin;
			return (centerGap - reach, centerGap + reach);
		}

		private static bool ContactWindow(Box buck, Vehicle car, Vector3 motion, float horizon, out float enter, out float exit,
			float approachRoom = 0f)
		{
			Vector3 offset = buck.Center - car.Body.Center;
			enter = 0f;
			exit = horizon;
			float length = buck.Radius(car.Forward) + car.Body.Radius(car.Forward) + Margin + approachRoom;
			float width = buck.Radius(car.Side) + car.Body.Radius(car.Side) + Margin + approachRoom;
			float along = Vector3.Dot(offset, car.Forward), across = Vector3.Dot(offset, car.Side);
			return Clip(-length - along, length - along, Vector3.Dot(motion, car.Forward), ref enter, ref exit) &&
				Clip(-width - across, width - across, Vector3.Dot(motion, car.Side), ref enter, ref exit);
		}

		private static bool Clip(float low, float high, float speed, ref float enter, ref float exit)
		{
			if (Mathf.Abs(speed) < 0.001f)
			{
				return low <= 0f && high >= 0f;
			}
			float first = low / speed, last = high / speed;
			enter = Mathf.Max(enter, Mathf.Min(first, last));
			exit = Mathf.Min(exit, Mathf.Max(first, last));
			return enter <= exit;
		}
	}
}
