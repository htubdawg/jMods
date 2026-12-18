using System;
using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// The drawn roads of the chase (owner, 2026-12-04: a loop per zone, each a mini track with its own personality, joined by
	/// connector roads). Corners are circular fillets between straights, like the earlier point-to-point route. Every loop starts
	/// at its fork, where the next connector peels off like a highway exit, and the previous connector merges into one of its
	/// straights. No Unity types, so the offline sims share the exact geometry.
	/// </summary>
	internal static class CourseLayout
	{
		internal const float RoadHalfWidth = 22f;
		internal const int Start = 0, ArcticLoop = 1, ArcticToPole = 2, PoleLoop = 3, PoleToVillage = 4, VillageLoop = 5,
			VillageToLake = 6, LakeLoop = 7, Exit = 8;
		internal const float StartZ = -370f;
		internal const float Staging = 240f;
		internal const float Runoff = 700f;
		private const float Spacing = 4f;

		internal static readonly CourseLeg[] Legs;
		private static readonly float[] Merges = new float[4];

		/// <summary>Distance along the exit road to the finish stripe.</summary>
		internal static readonly float FinishLocal;
		internal static readonly float FinishX, FinishZ;
		/// <summary>Distance along the Village-to-Lake road where the Workshop phase begins and where its hall stands.</summary>
		internal static readonly float WorkshopZoneStart;
		internal static readonly float HallLocal;

		/// <summary>Shootable gift stacks: fixed spots on the loops (leg, distance from its fork, side). The truck can meet each on any lap.</summary>
		internal static readonly (int Leg, float Local, float Side)[] GiftStacks =
		{
			(PoleLoop, 760f, -1f), (PoleLoop, 2650f, 1f), (VillageLoop, 1150f, 1f),
			(VillageLoop, 3700f, -1f), (LakeLoop, 600f, -1f), (LakeLoop, 3500f, 1f),
		};

		// Each loop: its fork (start point, on a straight) and its corners in driving order (x, z, setback).
		// Arctic Glacier: a fast opener. A long straight into a wide carousel, a quick flick over the glacier and a broad sweep home.
		private static readonly (float X, float Z) ArcticFork = (1250f, StartZ);
		private static readonly (float X, float Z, float S)[] ArcticCorners =
		{
			(1750f, StartZ, 300f), (1750f, 330f, 300f), (1200f, 330f, 200f), (900f, 630f, 180f),
			(450f, 630f, 250f), (100f, 250f, 250f), (100f, StartZ, 250f),
		};

		// North Pole Crossing (redrawn 2026-12-05: the owner found the old twin square lobes "just a basic circle"): a lopsided
		// figure eight whose diagonals still cross at grade at the Pole, with two halves of different character. East of the
		// Pole: a dogleg, right off the fork and then left against the grain, a fast run south and a long bottom straight back
		// onto the diagonal. West: a long narrow paperclip, a climb north beside the plaza, a tight hairpin and a drag strip home.
		private const float PoleX = 3900f, PoleZ = -150f, Lobe = 560f;
		private static readonly (float X, float Z) PoleFork = (PoleX + Lobe * 0.5f + 160f, PoleZ + Lobe * 0.5f);
		/// <summary>Where the Pole road turns off the loop's straight past the fork.</summary>
		private const float PoleRoadTurn = 4510f;
		private static readonly (float X, float Z, float S)[] PoleCorners =
		{
			(4680f, 130f, 150f), (4680f, -160f, 140f), (4960f, -160f, 140f), (4960f, -550f, 150f), (4300f, -550f, 100f),
			(3620f, 130f, 110f), (3620f, 420f, 150f), (3320f, 420f, 150f), (3320f, -430f, 140f),
			(3620f, -430f, 110f), (4180f, 130f, 110f),
		};

		// Village Streets: square town blocks, a stair-step through the houses and a chicane past the square.
		private static readonly (float X, float Z) VillageFork = (7100f, 850f);
		private static readonly (float X, float Z, float S)[] VillageCorners =
		{
			(7100f, 1250f, 180f), (6650f, 1250f, 150f), (6650f, 1700f, 150f), (5900f, 1700f, 180f),
			(5900f, 1300f, 140f), (5600f, 1300f, 140f), (5600f, 650f, 180f), (7100f, 650f, 180f),
		};

		// Frozen Lake: the finale. A long run along the shore, a tight hairpin at the far end and fast esses over the ice.
		private static readonly (float X, float Z) LakeFork = (11050f, -300f);
		private static readonly (float X, float Z, float S)[] LakeCorners =
		{
			(11500f, -300f, 250f), (11500f, 800f, 200f), (11100f, 800f, 200f), (11100f, 350f, 170f),
			(10700f, 150f, 220f), (10350f, 400f, 200f), (9900f, 400f, 250f), (9900f, -300f, 250f),
		};

		static CourseLayout()
		{
			CourseLeg arctic = Loop("Arctic Glacier", ArcticFork, ArcticCorners);
			CourseLeg pole = Loop("North Pole Crossing", PoleFork, PoleCorners);
			CourseLeg village = Loop("Village Streets", VillageFork, VillageCorners);
			CourseLeg lake = Loop("Frozen Lake", LakeFork, LakeCorners);

			var arcticMerge = (700f, StartZ);
			// The Glacier road joins the diagonal into the fork: the loop's last two corners.
			var (poleDiagonalFrom, poleDiagonalTo) = (PoleCorners[PoleCorners.Length - 2], PoleCorners[PoleCorners.Length - 1]);
			var poleMerge = Along(poleDiagonalFrom, poleDiagonalTo, 230f);
			var villageMerge = (5900f, 650f);
			var lakeMerge = (10300f, -300f);

			var legs = new CourseLeg[9];
			legs[Start] = Open("Arctic staging", (-Staging, StartZ), Array.Empty<(float, float, float)>(), arcticMerge);
			legs[ArcticLoop] = arctic;
			legs[ArcticToPole] = Open("Glacier road", ArcticFork, new[]
			{
				(1550f, StartZ, 200f), (2300f, -800f, 300f), Back(poleDiagonalFrom, poleDiagonalTo, 420f, 200f),
			}, poleMerge);
			legs[PoleLoop] = pole;
			legs[PoleToVillage] = Open("Pole road", PoleFork, new[]
			{
				(PoleRoadTurn, PoleFork.Z, 120f), (5200f, 650f, 260f),
			}, villageMerge);
			legs[VillageLoop] = village;
			legs[VillageToLake] = Open("Toy Works road", VillageFork, new[]
			{
				(7100f, 1080f, 130f), (7400f, 1380f, 250f), (8800f, 1380f, 350f), (9500f, 800f, 300f), (9500f, -300f, 250f),
			}, lakeMerge);
			legs[LakeLoop] = lake;
			legs[Exit] = Open("Arctic exit", LakeFork, new[] { (11300f, -300f, 170f), (11700f, -650f, 250f) },
				(13000f + Runoff, -650f));
			Legs = legs;

			CourseLeg[] loops = { arctic, pole, village, lake };
			int[] incoming = { Start, ArcticToPole, PoleToVillage, VillageToLake };
			for (int i = 0; i < loops.Length; i++)
			{
				CourseLeg road = legs[incoming[i]];
				Merges[i] = loops[i].Nearest(road.X[road.X.Length - 1], road.Z[road.Z.Length - 1], 0f, loops[i].Length).Local;
			}
			FinishX = 13000f;
			FinishZ = -650f;
			FinishLocal = legs[Exit].Nearest(FinishX, FinishZ, 0f, legs[Exit].Length).Local;
			HallLocal = legs[VillageToLake].Nearest(7750f, 1380f, 0f, legs[VillageToLake].Length).Local;
			WorkshopZoneStart = HallLocal - 160f;
		}

		/// <summary>Where the incoming road joins the loop, as a distance from the loop's fork.</summary>
		internal static float Merge(int loop) => Merges[loop];

		private static (float X, float Z) Along((float X, float Z, float S) from, (float X, float Z, float S) to, float distance)
		{
			float dx = to.X - from.X, dz = to.Z - from.Z;
			float length = (float)Math.Sqrt(dx * dx + dz * dz);
			return (from.X + dx / length * distance, from.Z + dz / length * distance);
		}

		/// <summary>A corner on the extension of a loop straight, behind its first end, so a connector can run onto it.</summary>
		private static (float X, float Z, float S) Back((float X, float Z, float S) from, (float X, float Z, float S) to, float distance, float setback)
		{
			var point = Along(from, to, -distance);
			return (point.X, point.Z, setback);
		}

		private static CourseLeg Loop(string name, (float X, float Z) fork, (float X, float Z, float S)[] corners)
		{
			List<(float X, float Z)> points = Fillet(fork, corners, fork);
			points.RemoveAt(points.Count - 1);
			return new CourseLeg(name, true, points);
		}

		private static CourseLeg Open(string name, (float X, float Z) start, (float X, float Z, float S)[] corners, (float X, float Z) end) =>
			new CourseLeg(name, false, Fillet(start, corners, end));

		/// <summary>Straights joined by cubic approximations of circular fillets, tangent to both straights.</summary>
		private static List<(float X, float Z)> Fillet((float X, float Z) start, (float X, float Z, float S)[] corners, (float X, float Z) end)
		{
			var points = new List<(float X, float Z)>();
			(float X, float Z) straightStart = start, previous = start;
			for (int i = 0; i < corners.Length; i++)
			{
				var (x, z, setback) = corners[i];
				(float X, float Z) next = i + 1 == corners.Length ? end : (corners[i + 1].X, corners[i + 1].Z);
				var incoming = Unit(x - previous.X, z - previous.Z);
				var outgoing = Unit(next.X - x, next.Z - z);
				(float X, float Z) entry = (x - incoming.X * setback, z - incoming.Z * setback);
				(float X, float Z) exit = (x + outgoing.X * setback, z + outgoing.Z * setback);
				float before = Dot(entry.X - straightStart.X, entry.Z - straightStart.Z, incoming.X, incoming.Z);
				if (before < -0.01f)
				{
					throw new InvalidOperationException($"Corner {i} at ({x}, {z}) overlaps the corner before it by {-before:0} units.");
				}
				Straight(points, straightStart, entry);
				float cosHalf = (float)Math.Sqrt(Math.Max(0f, (1f + Dot(incoming.X, incoming.Z, outgoing.X, outgoing.Z)) * 0.5f));
				float handle = (4f / 3f) * setback * cosHalf / (1f + cosHalf);
				(float X, float Z) a = (entry.X + incoming.X * handle, entry.Z + incoming.Z * handle);
				(float X, float Z) b = (exit.X - outgoing.X * handle, exit.Z - outgoing.Z * handle);
				int steps = Math.Max(1, (int)Math.Ceiling(2f * setback / Spacing));
				for (int step = 0; step < steps && setback > 0f; step++)
				{
					float t = (float)step / steps, s = 1f - t;
					float w0 = s * s * s, w1 = 3f * s * s * t, w2 = 3f * s * t * t, w3 = t * t * t;
					points.Add((w0 * entry.X + w1 * a.X + w2 * b.X + w3 * exit.X, w0 * entry.Z + w1 * a.Z + w2 * b.Z + w3 * exit.Z));
				}
				straightStart = exit;
				previous = (x, z);
			}
			Straight(points, straightStart, end);
			points.Add(end);
			return points;
		}

		private static void Straight(List<(float X, float Z)> points, (float X, float Z) from, (float X, float Z) to)
		{
			float dx = to.X - from.X, dz = to.Z - from.Z;
			int steps = (int)Math.Ceiling(Math.Sqrt(dx * dx + dz * dz) / Spacing);
			for (int i = 0; i < steps; i++)
			{
				float t = (float)i / steps;
				points.Add((from.X + dx * t, from.Z + dz * t));
			}
		}

		private static (float X, float Z) Unit(float x, float z)
		{
			float length = (float)Math.Sqrt(x * x + z * z);
			return (x / length, z / length);
		}

		private static float Dot(float ax, float az, float bx, float bz) => ax * bx + az * bz;
	}
}
