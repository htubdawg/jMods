using System;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// An ally's straight and cornering limits, taken from its equipped stats the way the game's car code uses them (0.419 decompile:
	/// <c>CarControllerNew.FixedUpdate</c>, <c>CarLink.Engine</c>, <c>EnemyController.AccelInGear</c>).
	/// </summary>
	internal struct CarPace
	{
		/// <summary>Fastest it goes on a straight: the redline in top gear, or less where drag and rolling stop it first.</summary>
		public float TopSpeed;
		/// <summary>Sideways grip at rest, in units/s²: each wheel holds <c>2 × tireGrip</c> per unit of its share of the weight.</summary>
		public float Grip;
		/// <summary>The car's <c>downForce</c>: extra weight of <c>downForce × v² / 10000</c> units/s², so more grip at speed.</summary>
		public float DownForce;

		/// <summary>Leave a reaction gap and enough road to brake to a player's speed.</summary>
		internal static float PlayerFollowingLimit(float gap, float playerSpeed)
		{
			float speed = Math.Max(0f, playerSpeed);
			float spare = Math.Max(0f, gap - 24f - speed * 0.50f);
			return (float)Math.Sqrt(speed * speed + 2f * 23f * spare);
		}
		/// <summary>The fastest it can take a bend of this radius: <c>v² = grip(v) × r</c>.</summary>
		internal float CornerSpeed(float radius, float gravity)
		{
			if (float.IsInfinity(radius) || float.IsNaN(radius))
			{
				return TopSpeed;
			}
			float load = DownForce / 10000f / Math.Max(1f, gravity);
			float denominator = 1f - Grip * radius * load;
			if (denominator <= 0f)
			{
				return TopSpeed;
			}
			return Math.Min(TopSpeed, (float)Math.Sqrt(Grip * radius / denominator));
		}

		/// <summary>Brake for bends on the driven branch, allowing for the tighter radius of an inside lane.</summary>
		internal float AllySpeedLimit(LoopCourse course, float distance, float lane, float gravity, float braking)
		{
			float limit = TopSpeed;
			for (float ahead = 0f; ahead <= 144f; ahead += 24f)
			{
				float radius = Math.Max(1f, course.CornerRadius(distance + ahead) - Math.Abs(lane));
				float bend = CornerSpeed(radius, gravity) * 0.97f;
				limit = Math.Min(limit, (float)Math.Sqrt(bend * bend + 2f * braking * ahead));
			}
			return limit;
		}

		/// <summary>Estimate top speed with the car's torque curve, gearing and drag.</summary>
		internal static CarPace From(float speedMultiplier, float engineAccel, float[] forwardRatios, float[] torque, float tireGrip,
			float downForce, float airDrag, float rollingFriction)
		{
			float top = 0f;
			foreach (float ratio in forwardRatios)
			{
				if (ratio > 0f)
				{
					top = Math.Max(top, speedMultiplier / ratio);
				}
			}
			float Net(float v)
			{
				float best = 0f;
				foreach (float ratio in forwardRatios)
				{
					float rev = ratio > 0f ? v * ratio / Math.Max(1f, speedMultiplier) : 2f;
					if (rev < 1f)
					{
						best = Math.Max(best, Curve(torque, rev) * ratio * engineAccel);
					}
				}
				// Rolling: (rollingFriction / 100 + the surface's 1) of a quarter of the weight at each of four wheels. Drag: v² / 10000.
				return best - (rollingFriction / 100f + 1f) - airDrag * v * v / 10000f;
			}
			// Where drag and rolling stop the car short of the redline.
			for (int i = 1; i <= 64; i++)
			{
				float v = top * i / 64f;
				if (Net(v) <= 0f)
				{
					top = top * (i - 1) / 64f;
					break;
				}
			}
			return new CarPace { TopSpeed = top, Grip = 2f * tireGrip, DownForce = downForce };
		}

		private static float Curve(float[] samples, float x)
		{
			if (samples == null || samples.Length < 2)
			{
				return 1f;
			}
			float at = Math.Clamp(x, 0f, 1f) * (samples.Length - 1);
			int i = Math.Min((int)Math.Floor(at), samples.Length - 2);
			return samples[i] + (samples[i + 1] - samples[i]) * (at - i);
		}

	}
}
