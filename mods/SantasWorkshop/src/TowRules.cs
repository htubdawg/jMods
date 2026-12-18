using System;
using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>Coordinates the tow and leaves the final stripe for the driver to cross.</summary>
	internal static class TowRules
	{
		internal const float MinimumTime = 2.2f;
		internal const float DepartureTime = 2.2f;
		internal const float DepartureSpeed = 52f;

		internal static (float Height, float Speed) DepartureRise(float time) => (time * (2f + time * 5.5f), 2f + time * 11f);

		/// <summary>Cars within this distance behind the leader are the pack (about 75 m): a straggler further back isn't its tail.</summary>
		internal const float PackSpan = 250f;

		internal const float CatchupLapFraction = 0.5f;
		internal static bool NeedsCatchup(float truck, float driver, float lapLength) => truck - driver > lapLength * CatchupLapFraction;

		/// <summary>A common countdown gives all machines time to receive the release before it happens.</summary>
		internal const float ReleaseLead = 0.9f;
		internal const float AirReleaseLead = 1.1f;
		internal const float AirLandingStart = 0.90f;
		internal const float AirClearance = 36f, AirApproachHeight = 7f;
		private const float AirApproachSpeed = 44f;
		internal const float TransferRolloutSpeed = 50f;
		internal const int TransferSlots = 6;
		internal const float TruckReadyGap = 105f;
		private const float TractorGap = 85f, RearGap = 30f, RowSpacing = 34f;
		private const float FinalApproach = 0.90f;
		private const float LiftTime = 0.5f, MergeEnd = 1.55f, CarryTime = 1.4f;
		internal const float RewardApproachSpeed = 30f;
		private const float RewardCruiseSpeed = 170f, MinRewardCruiseTime = 4f;
		internal const float CruiseHeight = 2.8f;
		internal const float ReleaseHeight = 1.2f;
		private const float LiftSpacing = 7f;

		internal static float Destination(float tail, float wreck, float finish, float frontLimit = float.PositiveInfinity)
		{
			// If every driver is out, tow forward from the wreck instead of waiting for a pack.
			float goal = float.IsPositiveInfinity(tail) ? wreck + 50f : tail - 25f;
			return Math.Min(frontLimit, Math.Clamp(goal, -120f, finish - 32f));
		}

		/// <summary>Keep clearance from the physical trailer and use a cab-relative floor through turns and room corrections.</summary>
		internal static float TrailingLimit(float tractor, float rear) => Math.Min(tractor - TractorGap, rear - RearGap);

		/// <summary>Reject nearby spots on an intersecting leg that are beside or ahead of the physical trailer.</summary>
		internal static bool ClearOfRear(float offsetX, float offsetZ, float rearForwardX, float rearForwardZ) =>
			offsetX * offsetX + offsetZ * offsetZ >= 135f * 135f ||
			offsetX * rearForwardX + offsetZ * rearForwardZ <= -30f;

		internal static float LimitTransferDistance(float distance, float frontLimit, int slot, float spacing = 1f) =>
			Math.Min(distance, frontLimit - RowSpacing * (slot / 2) * spacing);

		internal static float Speed(float rearSpeed) => Math.Max(55f, rearSpeed + 38f);

		internal static float ReleaseSpeed(float rearSpeed) => Math.Clamp(rearSpeed, 24f, 100f);

		/// <summary>Free-spinning tire surface speed for the cockpit while the tow owns the chassis.</summary>
		internal static float FreeWheelSpeed(float speed, float redline, float throttle, float brake, float dt)
		{
			float target = brake > 0f ? 0f : redline * throttle;
			float rate = Math.Abs(target) > Math.Abs(speed) ? 65f * throttle : 14f + brake;
			return speed + Math.Clamp(target - speed, -rate * dt, rate * dt);
		}

		/// <summary>
		/// The index of the pack's last car: the rearmost within <see cref="PackSpan"/> of the furthest along, ties to the lowest
		/// index; -1 with no cars.
		/// </summary>
		internal static int PackTail(IReadOnlyList<float> distances)
		{
			int leader = -1;
			for (int i = 0; i < distances.Count; i++)
			{
				if (leader < 0 || distances[i] > distances[leader])
				{
					leader = i;
				}
			}
			int last = leader;
			for (int i = 0; i < distances.Count; i++)
			{
				if (distances[i] >= distances[leader] - PackSpan && distances[i] < distances[last])
				{
					last = i;
				}
			}
			return last;
		}

		/// <summary>The grid has two lanes and enough room for the reindeer ahead of each row.</summary>
		internal static (float Distance, float Lane) TransferSlot(float start, int slot) =>
			(start - RowSpacing * (slot / 2), slot % 2 == 0 ? -11f : 11f);

		internal static float RewardApproach(float grid) => grid - RewardApproachSpeed * ReleaseLead;

		internal static float RewardCruiseTime(float span) => Math.Max(MinRewardCruiseTime, span / RewardCruiseSpeed);

		internal readonly struct FlightPickup
		{
			internal readonly float X, Y, Z, ForwardX, ForwardZ, Speed;

			internal FlightPickup(float x, float y, float z, float forwardX, float forwardZ, float speed)
			{
				(X, Y, Z, ForwardX, ForwardZ, Speed) = (x, y, z, forwardX, forwardZ, speed);
			}
		}

		internal readonly struct Pickup
		{
			internal readonly float Distance, Lane, Height;
			internal readonly float ForwardSpeed, SideSpeed, UpSpeed;

			internal Pickup((float Distance, float Lane, float Height) position, (float Forward, float Side, float Up) velocity)
			{
				(Distance, Lane, Height) = position;
				(ForwardSpeed, SideSpeed, UpSpeed) = velocity;
			}
		}

		/// <summary>Assign different heights only to cars whose paths can overlap while merging.</summary>
		internal static int FormationLifts((float Distance, float Lane, float Speed, float SideSpeed)?[] starts)
		{
			int lifts = 0;
			for (int slot = 0; slot < starts.Length; slot++)
			{
				if (!starts[slot].HasValue)
				{
					continue;
				}
				var a = starts[slot].Value;
				var goal = TransferSlot(0f, slot);
				float coast = CoastTime(CarryTime, CarryTime), drift = CoastTime(LiftTime, LiftTime);
				int used = 0;
				for (int other = 0; other < slot; other++)
				{
					if (!starts[other].HasValue)
					{
						continue;
					}
					var b = starts[other].Value;
					var end = TransferSlot(0f, other);
					float distance = a.Distance - b.Distance;
					float lane = a.Lane - b.Lane;
					float endDistance = goal.Distance - end.Distance;
					float endLane = goal.Lane - end.Lane;
					if (Crossing(distance, lane, endDistance, endLane) ||
						Crossing(distance + (a.Speed - b.Speed) * coast, lane + (a.SideSpeed - b.SideSpeed) * drift,
							endDistance, endLane))
					{
						used |= 1 << LiftLevel(lifts, other);
					}
				}
				int level = 0;
				while ((used & (1 << level)) != 0)
				{
					level++;
				}
				lifts |= level << (3 * slot);
			}
			return lifts;
		}

		internal static int LiftLevel(int lifts, int slot) => (lifts >> (3 * slot)) & 7;

		private static bool Crossing(float distance, float lane, float endDistance, float endLane)
		{
			float enter = 0f, exit = 1f;
			return Clip(distance, endDistance, 22f, ref enter, ref exit) && Clip(lane, endLane, 12f, ref enter, ref exit);
		}

		private static bool Clip(float from, float to, float halfWidth, ref float enter, ref float exit)
		{
			float delta = to - from;
			if (Math.Abs(delta) < 0.001f)
			{
				return Math.Abs(from) <= halfWidth;
			}
			float a = (-halfWidth - from) / delta, b = (halfWidth - from) / delta;
			enter = Math.Max(enter, Math.Min(a, b));
			exit = Math.Min(exit, Math.Max(a, b));
			return enter <= exit;
		}

		/// <summary>The two-wide formation moves as one using the host's progress and release clock.</summary>
		internal static float RewardFormationFront(float packStart, float grid, float progress)
		{
			float approach = RewardApproach(grid);
			return progress <= FinalApproach ? Mix(packStart, approach, progress / FinalApproach)
				: Mix(approach, grid, (progress - FinalApproach) / (1f - FinalApproach));
		}

		/// <summary>Carry momentum at pickup, briefly raise crossing cars, then fly at one common height.</summary>
		internal static (float Distance, float Lane, float Height) TransferPose(
			Pickup pickup, float formationFront, int slot, int liftLevel, float progress, float age,
			float frontLimit = float.PositiveInfinity)
		{
			float mergeAge = progress >= 1f ? MinimumTime : age;
			var goal = TransferSlot(formationFront, slot);
			float lift = progress >= 1f ? 1f : PickupBlend(age);
			float merge = Ease((mergeAge - LiftTime) / (MergeEnd - LiftTime));
			float lower = Ease((mergeAge - MergeEnd) / (MinimumTime - MergeEnd));
			float land = Ease((progress - FinalApproach) / (1f - FinalApproach));
			float drift = CoastTime(age, LiftTime);
			float distance = Mix(pickup.Distance + pickup.ForwardSpeed * CoastTime(age, CarryTime), goal.Distance, merge);
			float lane = Mix(pickup.Lane + pickup.SideSpeed * drift, goal.Lane, merge);
			float commonHeight = Mix(CruiseHeight, ReleaseHeight, land);
			float height = Mix(pickup.Height + pickup.UpSpeed * drift, commonHeight, lift) + LiftSpacing * liftLevel * (lift - lower);
			return (LimitTransferDistance(distance, frontLimit, slot, Math.Max(lift, merge)), lane, height);
		}

		private static float Mix(float from, float to, float t) => from + (to - from) * t;

		private static float Ease(float t)
		{
			t = Math.Clamp(t, 0f, 1f);
			return t * t * (3f - 2f * t);
		}

		// Integral of smoothstep, so acceleration eases in and out of cruise.
		internal static float SmoothRampDistance(float t) => t * t * t * (1f - 0.5f * t);

		internal static float PickupBlend(float age) => Ease(age / LiftTime);

		private static float CoastTime(float age, float duration)
		{
			float time = Math.Min(age, duration);
			return time * (1f - 0.5f * time / duration);
		}

		/// <summary>Time for a car to accelerate, cross and flare on the common room clock.</summary>
		internal static float AirCruiseTime(float flightSpan) => Math.Max(2.8f, 1.4f + flightSpan / 285f);

		internal static float AirProgress(float release, float clock, float begin, float cruiseTime)
		{
			if (release > 0f && clock >= release - AirReleaseLead)
			{
				return Mix(AirLandingStart, 1f, Math.Clamp(1f - (release - clock) / AirReleaseLead, 0f, 1f));
			}
			return AirLandingStart * Math.Clamp((clock - begin) / cruiseTime, 0f, 1f);
		}

		internal static float AirLandingHeight(float progress) => Mix(AirApproachHeight, ReleaseHeight,
			Ease((progress - AirLandingStart) / (1f - AirLandingStart) * 1.7f));

		internal static float AirApproach(float grid) => grid - AirApproachSpeed * AirReleaseLead;

		/// <summary>Roll along the road through the handoff with the same speed the driver receives.</summary>
		internal static float AirLandingFront(float grid, float progress)
		{
			float t = Math.Clamp((progress - AirLandingStart) / (1f - AirLandingStart), 0f, 1f);
			float time = AirReleaseLead * t;
			float ramp = 2f * AirReleaseLead * (1f - AirApproachSpeed / TransferRolloutSpeed);
			float distance = time < ramp ? TransferRolloutSpeed * ramp * SmoothRampDistance(time / ramp)
				: TransferRolloutSpeed * (time - ramp * 0.5f);
			return AirApproach(grid) + distance;
		}

		/// <summary>After the truck is destroyed the Arctic tow uses only the host clock.</summary>
		internal static float RewardProgress(float begin, float release, float clock) => clock < release - ReleaseLead
			? FinalApproach * Math.Clamp((clock - begin) / (release - begin - ReleaseLead), 0f, 1f)
			: Mix(FinalApproach, 1f, Math.Clamp(1f - (release - clock) / ReleaseLead, 0f, 1f));
	}
}
