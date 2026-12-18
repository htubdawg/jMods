using System;

namespace HalfGripSantasWorkshop
{
	/// <summary>The truck phase's common flight, drop and pickup timing.</summary>
	internal static class TruckFinaleRules
	{
		internal const int GiftsPerWave = 3;
		internal const float FlightTime = 2.3f;
		internal const float GiftFallTime = 0.95f;
		internal const float GiftLife = 26f;
		internal const float GiftLead = 70f, SleighSpeed = 138f;
		internal const float IceLife = 2.8f;
		internal const float IceStartHalfWidth = 2.2f;
		internal const float IceMaxHalfWidth = CourseLayout.RoadHalfWidth * 2f / 3f;
		internal static float IceHalfWidth(float age) => age >= 60f ? IceMaxHalfWidth :
			IceStartHalfWidth + (IceMaxHalfWidth - IceStartHalfWidth) * Math.Max(0f, age / 60f);
		internal const float IceGrip = 0.16f;

		internal static float WaveDistance(float start, float lapLength, int wave) => start + lapLength * (0.25f + wave * 0.5f);

		internal static float FlightDistance(float mark, float age) => mark - GiftLead + age * SleighSpeed;

		internal static float FlightHeight(float age)
		{
			float fromDropHeight = Math.Clamp(age / FlightTime, 0f, 1f);
			return 19f + 32f * fromDropHeight * fromDropHeight;
		}

		internal static float GiftLane(int index) => (index % GiftsPerWave - 1) * 11f;

		internal const float WreckSlideTime = 2.8f;

		/// <summary>Seconds of travel at the starting velocity, integrating a steady deceleration to rest.</summary>
		internal static float WreckTravel(float age)
		{
			float time = Math.Clamp(age, 0f, WreckSlideTime);
			return time * (1f - time / (2f * WreckSlideTime));
		}
	}

	/// <summary>A numbered flyover and the pickups claimed from it. IDs stay distinct across laps.</summary>
	internal readonly struct ResupplyWave
	{
		internal readonly int Index;
		internal readonly float DroppedAt;
		internal readonly byte Taken;

		internal ResupplyWave(int index, float droppedAt, byte taken = 0) =>
			(Index, DroppedAt, Taken) = (index, droppedAt, taken);

		internal bool GiftTaken(int gift) => (Taken & (1 << (gift % TruckFinaleRules.GiftsPerWave))) != 0;

		internal ResupplyWave TakeGift(int gift) =>
			new ResupplyWave(Index, DroppedAt, (byte)(Taken | (1 << (gift % TruckFinaleRules.GiftsPerWave))));
	}

	internal readonly struct TruckWreck
	{
		internal readonly float X, Y, Z, Yaw, VelocityX, VelocityZ;

		internal TruckWreck(float x, float y, float z, float yaw, float velocityX, float velocityZ) =>
			(X, Y, Z, Yaw, VelocityX, VelocityZ) = (x, y, z, yaw, velocityX, velocityZ);
	}
}
