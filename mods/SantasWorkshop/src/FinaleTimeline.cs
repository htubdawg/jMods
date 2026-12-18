using System;
using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// Where and when the Arctic exit's reward plays: the train runs in from the east on the North Pole railway and stops with its
	/// middle coach at the platform and the locomotive beside the finish stripe. Santa's sleigh makes low passes over the
	/// local driver before following the train to the station. Each machine plays the scene for its own driver.
	/// </summary>
	internal static class FinaleTimeline
	{
		internal const float UnitsPerMetre = 3.3f;
		/// <summary>The railway runs beside the exit straight, on the right of the road, this far from its centre line.</summary>
		internal const float RailOffset = 78f;
		internal const float RailheadHeight = 0.30f * UnitsPerMetre;
		internal const int Coaches = 3;
		internal const float CruiseSpeed = 70f;
		internal const float Braking = 5f;
		internal const float BrakeTime = CruiseSpeed / Braking;
		internal const float BrakeDistance = CruiseSpeed * CruiseSpeed / (2f * Braking);
		internal const float MaxApproach = 1700f;
		/// <summary>The train stops this long before the driver is due at the finish, so it is standing as they pass it.</summary>
		internal const float StopLead = 2.5f;
		/// <summary>On the exit road, past where it leaves the Frozen Lake, the driver is committed to the finish.</summary>
		internal const float TriggerLocal = 350f;
		internal const float SleighSpeed = 55f;
		/// <summary>The sleigh is beside the stopped locomotive this long after the train halts.</summary>
		internal const float SleighLag = 1.5f;

		internal const int FlyoverCount = 3;
		internal const float FlyoverPeriod = 2.35f;
		internal const float FlyoverDuration = FlyoverCount * FlyoverPeriod;
		internal const float EscortGap = 175f;
		internal const float EscortHeight = 35f;

		/// <summary>The sleigh crosses above the driver at the middle of each pass and climbs clear on either side.</summary>
		internal static (float Ahead, float Across, float Height) Flyover(float seconds)
		{
			double angle = Math.PI * Clamp(seconds, 0f, FlyoverDuration) / FlyoverPeriod;
			float across = (float)Math.Cos(angle);
			return (30f * (float)Math.Sin(2d * angle), 74f * across, 31f + 55f * across * across);
		}

		internal static float EscortJoin(float arrival) => Clamp(arrival - 1.5f, FlyoverDuration + 3.5f, FlyoverDuration + 8f);

		internal static (float X, float Y, float Z) Escort(float trainRemaining) =>
			(StopX + trainRemaining + EscortGap, EscortHeight, RailZ);

		internal static float RailZ => CourseLayout.FinishZ - RailOffset;
		internal static float RailWestX => CourseLayout.FinishX - 1000f;
		internal static float RailEastX => CourseLayout.FinishX + 2000f;
		internal static float PlatformX => CourseLayout.FinishX + 160f;
		/// <summary>Platform centre, between the rail and the road with its boarding edge on the rail.</summary>
		internal static float PlatformZ => RailZ + 16.6f;

		/// <summary>The locomotive's origin when the train stands: the train heads west (−X), so its coaches trail east.</summary>
		internal static float StopX => PlatformX + (ArcticModels.FirstCoachOffset - ArcticModels.CoachPitch) * UnitsPerMetre;

		/// <summary>Distance behind the locomotive's origin (east, along the rail) of a car's origin.</summary>
		internal static float CarBehind(int car) => car switch
		{
			0 => 0f,
			1 => -ArcticModels.TenderOffset * UnitsPerMetre,
			_ => -(ArcticModels.FirstCoachOffset - (car - 2) * ArcticModels.CoachPitch) * UnitsPerMetre,
		};

		/// <summary>When the train should stand, for a driver this far from the finish at this speed.</summary>
		internal static float StopTime(float remaining, float speed) =>
			Math.Max(4f, Clamp(remaining / Math.Max(speed, 60f), 6f, 30f) - StopLead);

		/// <summary>Distance the train starts from its stop to halt at <paramref name="stopTime"/>.</summary>
		internal static float Approach(float stopTime)
		{
			float distance = stopTime <= BrakeTime
				? 0.5f * Braking * stopTime * stopTime
				: BrakeDistance + CruiseSpeed * (stopTime - BrakeTime);
			return Math.Min(distance, MaxApproach);
		}

		/// <summary>Distance still to run and speed, <paramref name="t"/> seconds after starting <paramref name="approach"/> out.</summary>
		internal static (float Remaining, float Speed) Train(float approach, float t)
		{
			float start = approach >= BrakeDistance ? CruiseSpeed : (float)Math.Sqrt(2f * Braking * approach);
			float cruiseTime = Math.Max(0f, approach - BrakeDistance) / CruiseSpeed;
			if (t < cruiseTime)
			{
				return (approach - CruiseSpeed * t, CruiseSpeed);
			}
			float braking = t - cruiseTime;
			if (braking >= start / Braking)
			{
				return (0f, 0f);
			}
			float speed = start - Braking * braking;
			return (speed * speed / (2f * Braking), speed);
		}

		/// <summary>Seconds from the train's start until it stands.</summary>
		internal static float Arrival(float approach)
		{
			float start = approach >= BrakeDistance ? CruiseSpeed : (float)Math.Sqrt(2f * Braking * approach);
			return Math.Max(0f, approach - BrakeDistance) / CruiseSpeed + start / Braking;
		}

		/// <summary>
		/// The sleigh's line in course space (x, height, z): in from the east above the rail, low over the coaches, across the
		/// platform beside the standing locomotive, onto the road at the finish, down it over the arriving cars and up into the sky
		/// to the north-west. Low, it keeps over the rail corridor, the platform and the road, clear of the scenery.
		/// </summary>
		internal static (float X, float Y, float Z)[] SleighLine()
		{
			float stop = StopX, rail = RailZ, road = CourseLayout.FinishZ;
			return new[]
			{
				(stop + 1100f, 90f, rail),
				(stop + 500f, 34f, rail),
				(stop + 190f, 33f, rail),
				(stop + 60f, 40f, rail + 40f),
				(stop - 70f, 38f, road),
				(stop - 450f, 46f, road),
				(stop - 850f, 120f, road + 280f),
				(stop - 1250f, 300f, road + 900f),
			};
		}

		/// <summary>Index of the line point beside the standing locomotive, where the sleigh is due <see cref="SleighLag"/> after the stop.</summary>
		internal const int SleighBesideEngine = 3;

		internal const int SleighSteps = 24;

		/// <summary>The line through <see cref="SleighLine"/> as a Catmull–Rom curve, densely sampled with its arc length.</summary>
		internal static ((float X, float Y, float Z)[] Points, float[] Arc) SleighFlight()
		{
			var line = SleighLine();
			var points = new List<(float X, float Y, float Z)>();
			var arc = new List<float>();
			for (int i = 0; i + 1 < line.Length; i++)
			{
				var p0 = line[Math.Max(i - 1, 0)];
				var p1 = line[i];
				var p2 = line[i + 1];
				var p3 = line[Math.Min(i + 2, line.Length - 1)];
				bool last = i + 2 == line.Length;
				for (int s = 0; s < SleighSteps || (last && s == SleighSteps); s++)
				{
					float t = (float)s / SleighSteps;
					var point = (CatmullRom(p0.X, p1.X, p2.X, p3.X, t), CatmullRom(p0.Y, p1.Y, p2.Y, p3.Y, t),
						CatmullRom(p0.Z, p1.Z, p2.Z, p3.Z, t));
					if (points.Count == 0)
					{
						arc.Add(0f);
					}
					else
					{
						var prev = points[points.Count - 1];
						float dx = point.Item1 - prev.X, dy = point.Item2 - prev.Y, dz = point.Item3 - prev.Z;
						arc.Add(arc[arc.Count - 1] + (float)Math.Sqrt(dx * dx + dy * dy + dz * dz));
					}
					points.Add(point);
				}
			}
			return (points.ToArray(), arc.ToArray());
		}

		/// <summary>Arc length along the sampled flight to a point of <see cref="SleighLine"/>.</summary>
		internal static float ArcTo(float[] arc, int linePoint) => arc[Math.Min(linePoint * SleighSteps, arc.Length - 1)];

		private static float CatmullRom(float p0, float p1, float p2, float p3, float t) =>
			0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * (t * t) + (3f * p1 - p0 - 3f * p2 + p3) * (t * t * t));

		private static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
	}
}
