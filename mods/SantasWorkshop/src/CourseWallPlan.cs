using System;
using System.Collections.Generic;
using System.Numerics;

namespace HalfGripSantasWorkshop
{
	/// <summary>The outside of each village road corridor, including the arms of its forks and merges.</summary>
	internal static class CourseWallPlan
	{
		internal const float Setback = 30.5f, SceneryClearance = 35f;
		private const float JunctionLength = 520f, EndTaper = 24f;
		private static readonly (int Loop, int Incoming, int Outgoing)[] zones =
		{
			(CourseLayout.VillageLoop, CourseLayout.PoleToVillage, CourseLayout.VillageToLake),
			(CourseLayout.LakeLoop, CourseLayout.VillageToLake, CourseLayout.Exit),
		};

		internal readonly struct Segment
		{
			internal readonly Vector2 A, B, OutA, OutB;
			internal readonly float HeightA, HeightB;

			internal Segment(Vector2 a, Vector2 b, Vector2 outA, Vector2 outB, float heightA, float heightB)
			{
				A = a;
				B = b;
				OutA = outA;
				OutB = outB;
				HeightA = heightA;
				HeightB = heightB;
			}
		}

		private sealed class Strip
		{
			internal readonly List<Segment> Edges = new List<Segment>();
			internal int SideEdges;
			internal Vector2 Min = new Vector2(float.PositiveInfinity);
			internal Vector2 Max = new Vector2(float.NegativeInfinity);

			internal bool Eclipses(Segment wall, float at, bool earlier)
			{
				// Keep the midpoint in double precision so a shallow merge cannot round a sliver onto its boundary.
				double x = wall.A.X + ((double)wall.B.X - wall.A.X) * at;
				double z = wall.A.Y + ((double)wall.B.Y - wall.A.Y) * at;
				if (x < Min.X || x > Max.X || z < Min.Y || z > Max.Y) return false;
				bool inside = false;
				foreach (Segment edge in Edges)
				{
					Vector2 a = edge.A, b = edge.B;
					Vector2 span = b - a;
					if (Math.Abs(Cross(wall.B - wall.A, span)) < 1e-6 &&
						Math.Abs((x - a.X) * span.Y - (z - a.Y) * span.X) < 1e-6 &&
						x >= Math.Min(a.X, b.X) && x <= Math.Max(a.X, b.X) &&
						z >= Math.Min(a.Y, b.Y) && z <= Math.Max(a.Y, b.Y))
					{
						return earlier;
					}
					if ((a.Y > z) != (b.Y > z) && x < a.X + (z - a.Y) * span.X / span.Y)
					{
						inside = !inside;
					}
				}
				return inside;
			}
		}

		internal static bool Encloses(int leg, float local)
		{
			foreach (var (loop, incoming, outgoing) in zones)
			{
				if (leg == loop || (leg == incoming && local >= CourseLayout.Legs[leg].Length - JunctionLength) ||
					(leg == outgoing && local <= JunctionLength)) return true;
			}
			return false;
		}

		internal static IReadOnlyList<Segment> Build(bool lake)
		{
			var (loop, incoming, outgoing) = zones[lake ? 1 : 0];
			CourseLeg entry = CourseLayout.Legs[incoming], exit = CourseLayout.Legs[outgoing];
			CourseLeg lap = CourseLayout.Legs[loop];
			Strip[] strips =
			{
				MakeStrip(lap, 0f, lap.Length, false, false, lake),
				MakeStrip(entry, entry.Length - JunctionLength, entry.Length, true, false, lake),
				MakeStrip(exit, 0f, JunctionLength, false, true, lake),
			};
			var walls = new List<Segment>();
			var cuts = new List<float>();
			for (int index = 0; index < strips.Length; index++)
			{
				Strip strip = strips[index];
				for (int i = 0; i < strip.SideEdges; i++)
				{
					Segment edge = strip.Edges[i];
					cuts.Clear();
					cuts.Add(0f);
					cuts.Add(1f);
					for (int j = 0; j < strips.Length; j++)
					{
						if (j == index) continue;
						foreach (Segment other in strips[j].Edges)
						{
							SplitAtIntersection(edge, other, cuts);
						}
					}
					cuts.Sort();
					for (int k = 1; k < cuts.Count; k++)
					{
						float first = cuts[k - 1], last = cuts[k];
						if ((last - first) * Vector2.Distance(edge.A, edge.B) < 0.002f) continue;
						float middle = (first + last) * 0.5f;
						bool hidden = false;
						for (int j = 0; j < strips.Length && !hidden; j++)
						{
							if (j == index) continue;
							// Drop portions inside another road. At a shared straight edge, keep the first strip's wall.
							hidden = strips[j].Eclipses(edge, middle, j < index);
						}
						if (!hidden)
						{
							walls.Add(new Segment(Vector2.Lerp(edge.A, edge.B, first), Vector2.Lerp(edge.A, edge.B, last),
								Vector2.Lerp(edge.OutA, edge.OutB, first), Vector2.Lerp(edge.OutA, edge.OutB, last),
								Lerp(edge.HeightA, edge.HeightB, first), Lerp(edge.HeightA, edge.HeightB, last)));
						}
					}
				}
			}
			return walls;
		}

		private static Strip MakeStrip(CourseLeg road, float first, float last, bool taperStart, bool taperEnd, bool lake)
		{
			var samples = new List<float> { first };
			foreach (float distance in road.Arc)
			{
				if (distance > first && distance < last) samples.Add(distance);
			}
			samples.Add(last);
			var strip = new Strip();
			foreach (float side in new[] { -1f, 1f })
			{
				var previous = Boundary(first, side);
				for (int i = 1; i < samples.Count; i++)
				{
					var next = Boundary(samples[i], side);
					strip.Edges.Add(new Segment(previous.Point, next.Point, previous.Out, next.Out, previous.Height, next.Height));
					strip.Min = Vector2.Min(strip.Min, Vector2.Min(previous.Point, next.Point));
					strip.Max = Vector2.Max(strip.Max, Vector2.Max(previous.Point, next.Point));
					previous = next;
				}
			}
			strip.SideEdges = strip.Edges.Count;
			if (!road.Closed)
			{
				// End edges close the polygon used for clipping. They never become cross-road walls.
				strip.Edges.Add(new Segment(Boundary(first, -1f).Point, Boundary(first, 1f).Point, default, default, 0f, 0f));
				strip.Edges.Add(new Segment(Boundary(last, -1f).Point, Boundary(last, 1f).Point, default, default, 0f, 0f));
			}
			return strip;

			(Vector2 Point, Vector2 Out, float Height) Boundary(float at, float side)
			{
				var (x, z) = road.Point(at);
				var (ax, az) = road.Point(at - 3f);
				var (bx, bz) = road.Point(at + 3f);
				Vector2 direction = Vector2.Normalize(new Vector2(bx - ax, bz - az));
				Vector2 outward = new Vector2(direction.Y, -direction.X) * side;
				Vector2 point = new Vector2(x, z) + outward * Setback;
				float height = lake ? 6.2f + MathF.Sin(point.X * 0.09f + point.Y * 0.06f) * 0.7f : 5.8f;
				if (taperStart) height *= Math.Clamp((at - first) / EndTaper, 0f, 1f);
				if (taperEnd) height *= Math.Clamp((last - at) / EndTaper, 0f, 1f);
				return (point, outward, height);
			}
		}

		private static void SplitAtIntersection(Segment a, Segment b, List<float> cuts)
		{
			Vector2 r = a.B - a.A, s = b.B - b.A, offset = b.A - a.A;
			float denominator = Cross(r, s);
			if (Math.Abs(denominator) > 1e-6f)
			{
				float t = Cross(offset, s) / denominator, u = Cross(offset, r) / denominator;
				if (t > 0f && t < 1f && u >= 0f && u <= 1f) cuts.Add(t);
			}
			else if (Math.Abs(Cross(offset, r)) <= 0.001f)
			{
				// Coincident approach roads may share only part of an edge.
				float length = Vector2.Dot(r, r);
				float first = Vector2.Dot(offset, r) / length, last = Vector2.Dot(b.B - a.A, r) / length;
				if (first > 0f && first < 1f) cuts.Add(first);
				if (last > 0f && last < 1f) cuts.Add(last);
			}
		}

		private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
		private static float Lerp(float a, float b, float t) => a + (b - a) * t;
	}
}
