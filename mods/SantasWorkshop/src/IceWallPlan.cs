using System;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// The Arctic start's ice wall (PLAN P1: the truck bursts out through it at green) and the flight of its eight fragments.
	/// No Unity types, so <c>tools/routecheck</c> can check that the debris stops short of the back row of the grid.
	/// Cosmetic and per machine: the seed is fixed so every run and the check see the same burst.
	/// </summary>
	internal static class IceWallPlan
	{
		internal const float UnitsPerMetre = 3.3f;
		/// <summary>The authored wall is 14 m by 4.8 m; a little larger covers the 44-unit road and hides the truck's stacks.</summary>
		internal const float Scale = 1.15f;
		/// <summary>Unrolled distance of the wall's middle plane on the staging straight, between the parked truck and the grid.</summary>
		internal const float WallDistance = -134f;
		/// <summary>Half the wall's thickness in units (the fragments reach 0.7 m either side), with a margin.</summary>
		internal const float HalfDepth = 1.2f * Scale * UnitsPerMetre;
		/// <summary>Half the wall's width in units (the outer fragments reach 7.5 m from the pivot).</summary>
		internal const float HalfWidth = 7.5f * Scale * UnitsPerMetre;
		internal const float Height = 4.8f * Scale * UnitsPerMetre;
		/// <summary>The tractor's distance when its bumper meets the wall's back face.</summary>
		internal const float BreakDistance = WallDistance - HalfDepth - BossBrain.TractorBumper;
		/// <summary>Without a local chase (a room of two humans) the wall breaks when the truck would have reached it.</summary>
		internal const float BreakDelay = (BreakDistance - BossBrain.StartDistance) / BossBrain.LaunchSpeed;
		internal const float Gravity = 50f;
		internal const float Friction = 55f;
		/// <summary>A fragment's centre at rest, a little below its own half height so it sits into the snow.</summary>
		internal const float RestHeight = 1.0f * Scale * UnitsPerMetre;
		/// <summary>Half a fragment's longest extent, for clearance checks.</summary>
		internal const float PieceReach = 2.7f * Scale * UnitsPerMetre;
		internal const float RestFor = 6f;
		internal const float SinkTime = 2f;
		internal const float SinkDepth = 3.8f * Scale * UnitsPerMetre;
		internal const float Lifetime = 10.5f;
		private const ulong Seed = 0x1CE5_1A11_2026_1204UL;

		internal static int Count => ArcticModels.WallPieces.Length;

		/// <summary>A fragment's place in the intact wall, in units: across the road (+ to the driver's right) and up.</summary>
		internal static (float Side, float Up) Rest(int piece)
		{
			var (_, x, y) = ArcticModels.WallPieces[piece];
			return (x * Scale * UnitsPerMetre, y * Scale * UnitsPerMetre);
		}

		/// <summary>
		/// Launch velocity (units/s) and spin. The middle pieces go high and wide so the truck drives under them; all go forward,
		/// the way the truck pushes them, but slowly, so they land well behind the grid.
		/// </summary>
		internal static (float Side, float Up, float Forward, float AxisX, float AxisY, float AxisZ, float Spin) Launch(int piece)
		{
			var rng = new Rng(Seed + (ulong)piece * 0x9E37UL);
			float u1 = Unit(rng), u2 = Unit(rng), u3 = Unit(rng), u4 = Unit(rng), u5 = Unit(rng), u6 = Unit(rng);
			var (side, up) = Rest(piece);
			bool middle = Math.Abs(side) < 3f * Scale * UnitsPerMetre;
			bool top = up > 2.3f * Scale * UnitsPerMetre;
			float sign = side < 0f ? -1f : 1f;
			float vSide = sign * ((middle ? 15f : 7f) + 7f * u1);
			float vUp = (middle ? 16f : 7f) + 5f * u2 + (top ? 3f : 0f);
			float vForward = 11f + 7f * u3;
			float ax = u4 - 0.5f, ay = u5 - 0.5f, az = u6 - 0.5f + 0.6f * sign;
			float length = (float)Math.Sqrt(ax * ax + ay * ay + az * az);
			return (vSide, vUp, vForward, ax / length, ay / length, az / length, 160f + 260f * u1);
		}

		/// <summary>Seconds from the break until the fragment comes down on the snow, where its landing thud plays.</summary>
		internal static float LandTime(int piece)
		{
			var (_, startUp) = Rest(piece);
			float up = Launch(piece).Up;
			float drop = Math.Max(0f, startUp - RestHeight);
			return (up + (float)Math.Sqrt(up * up + 2f * Gravity * drop)) / Gravity;
		}

		/// <summary>
		/// Offset from the fragment's rest place (across, up, forward along the road) and its spin angle in degrees, at a time
		/// after the break: a ballistic arc, a slide to a stop on landing, a rest, then a slow sink into the snow.
		/// </summary>
		internal static (float Side, float Up, float Forward, float Angle) Pose(int piece, float time)
		{
			var (_, startUp) = Rest(piece);
			var v = Launch(piece);
			float land = LandTime(piece);
			float horizontal = (float)Math.Sqrt(v.Side * v.Side + v.Forward * v.Forward);
			float slide = horizontal / Friction;
			float t = Math.Max(0f, time);
			float travel, up, angle;
			if (t < land)
			{
				travel = t;
				up = v.Up * t - 0.5f * Gravity * t * t;
				angle = v.Spin * t;
			}
			else
			{
				float s = Math.Min(t - land, slide);
				// Slide distance as a fraction of the flight speed, so the direction is kept.
				travel = land + s - 0.5f * Friction / Math.Max(horizontal, 1e-3f) * s * s;
				up = RestHeight - startUp;
				angle = v.Spin * land + v.Spin * (s - 0.5f * s * s / Math.Max(slide, 1e-3f)) * 0.5f;
			}
			float rest = land + slide;
			if (t > rest + RestFor)
			{
				up -= SinkDepth * Math.Min(1f, (t - rest - RestFor) / SinkTime);
			}
			return (v.Side * travel, up, v.Forward * travel, angle);
		}

		private static float Unit(Rng rng) => (float)((rng.Next() >> 11) * (1.0 / 9007199254740992.0));
	}
}
