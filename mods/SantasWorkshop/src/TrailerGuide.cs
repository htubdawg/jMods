using System;

namespace HalfGripSantasWorkshop
{
	/// <summary>Finds the road point under the tandem while keeping the trailer's wheelbase fixed.</summary>
	internal static class TrailerGuide
	{
		// Covers wheel rise at the roll and pitch limits even when the physical hitch stretches.
		internal const float GroundProbe = 1.6f;
		internal const float YawLimit = 45f;

		/// <summary>The axle is behind the pin, so its rightward sweep turns the trailer's nose left.</summary>
		internal static float SwipeYaw(float roadYaw, float offset, float wheelbase) =>
			Math.Clamp(roadYaw - MathF.Asin(Math.Clamp(offset / wheelbase, -1f, 1f)) * (180f / MathF.PI), -YawLimit, YawLimit);

		/// <summary>Return toward the resting tilt without locking out suspension travel through a bend.</summary>
		internal static float RestoringAcceleration(float tilt, float angularSpeed) => -12f * tilt - 5f * angularSpeed;

		internal static (float X, float Z) RoadAxle(LoopCourse course, float distance, float pinX, float pinZ,
			float wheelbase, float lane)
		{
			float low = 0f, high = wheelbase * 1.5f;
			float wheelbaseSquared = wheelbase * wheelbase;
			for (int i = 0; i < 12; i++)
			{
				float behind = (low + high) * 0.5f;
				var (x, z) = RoadPoint(course, distance - behind, lane);
				float dx = pinX - x, dz = pinZ - z;
				if (dx * dx + dz * dz < wheelbaseSquared)
				{
					low = behind;
				}
				else
				{
					high = behind;
				}
			}
			return RoadPoint(course, distance - (low + high) * 0.5f, lane);
		}

		private static (float X, float Z) RoadPoint(LoopCourse course, float distance, float lane)
		{
			var (x, z, fx, fz) = course.Sample(distance);
			return (x + fz * lane, z - fx * lane);
		}
	}
}
