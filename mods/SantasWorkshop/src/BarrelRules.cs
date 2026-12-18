using System;

namespace HalfGripSantasWorkshop
{
	/// <summary>Pickup limits shared by the chase and its offline simulation.</summary>
	internal static class BarrelRules
	{
		internal const float LaneWidth = 11f;
		internal const float AmmoBlastRadius = LaneWidth * 1.7f;
		internal const float RedBlastRadius = LaneWidth * 2f;
		internal const int AllyRefillAt = 3;
		private const float HumanClaimBuffer = 0.25f;

		/// <summary>Keep the barrel available through a human's estimated arrival, with room for delayed room updates.</summary>
		internal static bool ReserveAmmoForHuman(float humanArrival, float timeLeft) => humanArrival <= timeLeft + HumanClaimBuffer;

		/// <summary>Shift a middle-lane blast so the far edge of the road has room to escape.</summary>
		internal static float RedBlastLane(float lane, float targetLateral) =>
			lane == 0f ? (targetLateral < 0f ? -LaneWidth : LaneWidth) : lane;

		internal static float TargetLane(BossBrain.Throw kind, float targetLateral)
		{
			float lane = Math.Clamp((float)Math.Round(targetLateral / LaneWidth), -1f, 1f) * LaneWidth;
			return kind == BossBrain.Throw.Explosive ? RedBlastLane(lane, targetLateral) : lane;
		}

		/// <summary>
		/// Owner (2026-12-16): the second barrel of a Village Streets pair leaves this long after the first, on the shared race clock,
		/// rather than on the same tick.
		/// </summary>
		internal const float PairStagger = 0.5f;

		/// <summary>Keep both throws on the same side so large blasts still leave the opposite edge open.</summary>
		internal static float PairedLane(BossBrain.Throw kind, float firstLane, float targetLateral)
		{
			float side = firstLane == 0f ? (targetLateral < 0f ? -1f : 1f) : Math.Sign(firstLane);
			return firstLane == 0f ? side * LaneWidth : kind == BossBrain.Throw.Explosive ? side * LaneWidth * 0.5f : 0f;
		}

		internal static bool CanClaimAmmo(float carDistance, float rolloutDistance)
		{
			float offset = carDistance - rolloutDistance;
			return offset >= -85f && offset <= 20f;
		}

		internal static int AmmoThatFits(int magazines, int entitiesPerMagazine, int room)
		{
			long requested = (long)Math.Max(0, magazines) * Math.Max(1, entitiesPerMagazine);
			return (int)Math.Min(requested, Math.Max(0, room));
		}

		/// <summary>Estimate how soon a car can touch a rollout while leaving time for a lane change.</summary>
		internal static float ApproachTime(float distance, float lane, float speed, float pickup, float pickupLane)
		{
			float gap = pickup - distance;
			float sideways = Math.Max(0f, Math.Abs(pickupLane - lane) - 3f);
			if (gap < -4f || gap > 85f || (sideways > 4f && gap < sideways * 1.5f))
			{
				return float.PositiveInfinity;
			}
			return Math.Max(Math.Max(0f, gap - 5f) / Math.Max(25f, speed), sideways / 16f);
		}

		/// <summary>How far ahead a car is swept for a touch (seconds, and units more), Open World's contact physics' figures.</summary>
		internal const double TouchAhead = 0.3, TouchExtra = 2.0, TouchMargin = 0.2;

		/// <summary>The game's car's half length and width (units), as Open World's contact physics takes them.</summary>
		internal const double CarHalfLength = 7.5, CarHalfWidth = 2.7;

		// Copied from Open World (htubdawg/HalfGripOpenWorld, OpenWorld/src/TrafficPhysics.cs, Sweeps, at
		// 008ce305da0c8991e85a5bee0bd0cc6b51bfc48e), unchanged: the test its contact physics makes a drawn car real by, a moment before
		// the player's car would touch it.
		/// <summary>
		/// Whether the player's box (middle <paramref name="px"/>, <paramref name="pz"/>, facing unit <paramref name="fx"/>, <paramref name="fz"/>,
		/// half length and width <paramref name="pl"/>, <paramref name="pw"/>) swept along its velocity for <paramref name="ahead"/> seconds and
		/// <paramref name="extra"/> units more meets the other box (middle <paramref name="ox"/>, <paramref name="oz"/>, facing <paramref name="hx"/>,
		/// <paramref name="hz"/>, half <paramref name="ol"/> by <paramref name="ow"/>), each grown by <paramref name="margin"/>: the separating axis
		/// test of the two rectangles, the player's grown to cover its sweep (the old traffic's <c>TrafficDrive.Sweeps</c>).
		/// </summary>
		internal static bool Sweeps(double px, double pz, double fx, double fz, double pl, double pw, double vx, double vz, double ahead, double extra,
			double ox, double oz, double hx, double hz, double ol, double ow, double margin = 0.0)
		{
			double speed = Math.Sqrt(vx * vx + vz * vz);
			double sx = vx * ahead, sz = vz * ahead;
			if (speed > 0.1)
			{
				sx += vx / speed * extra;
				sz += vz / speed * extra;
			}
			// The sweep's middle, and the player's box grown by half the sweep along its length and its width.
			double cx = px + sx * 0.5, cz = pz + sz * 0.5;
			double rx = fz, rz = -fx;
			double l = pl + Math.Abs(sx * fx + sz * fz) * 0.5 + margin, w = pw + Math.Abs(sx * rx + sz * rz) * 0.5 + margin;
			double hrx = hz, hrz = -hx;
			double l2 = ol + margin, w2 = ow + margin;
			double dx = ox - cx, dz = oz - cz;
			if (dx * dx + dz * dz > (l + w + l2 + w2) * (l + w + l2 + w2))
			{
				return false;
			}
			// Each box's reach along an axis: its half length times the cosine to it plus its half width times the sine.
			double ff = Math.Abs(fx * hx + fz * hz), fr = Math.Abs(fx * hrx + fz * hrz);
			double rf = Math.Abs(rx * hx + rz * hz), rr = Math.Abs(rx * hrx + rz * hrz);
			return Math.Abs(dx * fx + dz * fz) <= l + l2 * ff + w2 * fr
				&& Math.Abs(dx * rx + dz * rz) <= w + l2 * rf + w2 * rr
				&& Math.Abs(dx * hx + dz * hz) <= l2 + l * ff + w * rf
				&& Math.Abs(dx * hrx + dz * hrz) <= w2 + l * fr + w * rr;
		}
	}
}
