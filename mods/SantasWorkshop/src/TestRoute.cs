using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Unity side of the course: the grid, the finish stripe, the road meshes and the stock racing line.</summary>
	internal static class TestRoute
	{
		internal const float StartZ = CourseLayout.StartZ;
		internal const float Staging = CourseLayout.Staging;
		internal static readonly float FinishX = CourseLayout.FinishX;
		internal static readonly float FinishZ = CourseLayout.FinishZ;
		internal const float Runoff = CourseLayout.Runoff;
		internal const float HalfWidth = CourseLayout.RoadHalfWidth;
		internal const float GridLaneOffset = 11f;
		internal const float SnowHeight = -0.15f;
		internal const int GridSize = 6;
		private const float WaypointSpacing = 40f;

		/// <summary>
		/// Control points for Stadium's racing line: each road once, each loop once round from where it is entered. The stock
		/// systems only use it for the minimap, AI corner speeds and stock driving on the final exit road.
		/// </summary>
		internal static IEnumerable<Vector3> ControlPoints()
		{
			int[] legs = { CourseLayout.Start, CourseLayout.ArcticLoop, CourseLayout.ArcticToPole, CourseLayout.PoleLoop,
				CourseLayout.PoleToVillage, CourseLayout.VillageLoop, CourseLayout.VillageToLake, CourseLayout.LakeLoop, CourseLayout.Exit };
			for (int i = 0; i < legs.Length; i++)
			{
				CourseLeg road = CourseLayout.Legs[legs[i]];
				float from = 0f, to = road.Length;
				if (road.Closed)
				{
					// Entered at the merge, once round, and on to the fork where the next road leaves.
					from = CourseLayout.Merge(System.Array.IndexOf(LoopCourse.Loops, legs[i]));
					to = road.Length * 2f;
				}
				int steps = (int)Math.Ceiling((to - from) / WaypointSpacing);
				bool last = i + 1 == legs.Length;
				for (int step = 0; step < steps + (last ? 1 : 0); step++)
				{
					var (x, z) = road.Point(road.Closed ? from + (to - from) * step / steps : Math.Min(from + (to - from) * step / steps, road.Length));
					yield return new Vector3(x, 0f, z);
				}
			}
		}

		/// <summary>Keep the same interpolation as Half Grip's sampler, with extrapolated end tangents.</summary>
		internal static List<Vector3> SampleOpen(IReadOnlyList<Vector3> controls, int steps)
		{
			var samples = new List<Vector3>((controls.Count - 1) * steps + 1);
			for (int i = 0; i + 1 < controls.Count; i++)
			{
				Vector3 b = controls[i], c = controls[i + 1];
				Vector3 a = i == 0 ? 2f * b - c : controls[i - 1];
				Vector3 d = i + 2 == controls.Count ? 2f * c - b : controls[i + 2];
				for (int j = 0; j < steps; j++)
				{
					float t = (float)j / steps;
					float tt = t * t;
					samples.Add(0.5f * (2f * b + (-a + c) * t + (2f * a - 5f * b + 4f * c - d) * tt +
						(-a + 3f * b - 3f * c + d) * tt * t));
				}
			}
			samples.Add(controls[controls.Count - 1]);
			return samples;
		}

		internal static bool CrossedFinish(Vector3 before, Vector3 after)
		{
			if (before.x >= FinishX || after.x < FinishX)
			{
				return false;
			}
			float atLine = (FinishX - before.x) / (after.x - before.x);
			float z = before.z + atLine * (after.z - before.z);
			return Math.Abs(z - FinishZ) <= HalfWidth;
		}

		private static IEnumerable<Vector3> Straight(Vector3 from, Vector3 to)
		{
			int steps = (int)Math.Ceiling((to - from).magnitude / WaypointSpacing);
			for (int i = 0; i < steps; i++)
			{
				yield return from + (to - from) * ((float)i / steps);
			}
		}

		internal static Vector3 GridSlot(int index)
		{
			float x = -30f - 27f * (index / 2);
			float z = StartZ + (index % 2 == 0 ? GridLaneOffset : -GridLaneOffset);
			return new Vector3(x, 0f, z);
		}

		internal static (Surface Road, Surface Paint, Surface Snow) BuildSurfaces(IReadOnlyList<CourseLeg> legs)
		{
			Surface road = new Surface();
			Surface paint = new Surface();
			Surface field = new Surface();
			float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
			float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
			for (int leg = 0; leg < legs.Count; leg++)
			{
				CourseLeg course = legs[leg];
				var centers = new Vector3[course.X.Length];
				// Connectors sit a hair above the loops they join, so the shared asphalt at a fork doesn't flicker.
				float lift = course.Closed ? 0f : 0.012f;
				for (int i = 0; i < centers.Length; i++)
				{
					centers[i] = new Vector3(course.X[i], lift, course.Z[i]);
					minX = Math.Min(minX, course.X[i]);
					maxX = Math.Max(maxX, course.X[i]);
					minZ = Math.Min(minZ, course.Z[i]);
					maxZ = Math.Max(maxZ, course.Z[i]);
				}
				AddStrip(road, paint, centers, course.Closed);
			}
			const float margin = 1500f;
			field.Quad(new Vector3(minX - margin, SnowHeight, maxZ + margin), new Vector3(minX - margin, SnowHeight, minZ - margin),
				new Vector3(maxX + margin, SnowHeight, maxZ + margin), new Vector3(maxX + margin, SnowHeight, minZ - margin));

			PaintLine(paint, 0f, StartZ);
			PaintLine(paint, FinishX, FinishZ);
			return (road, paint, field);
		}

		private static void AddStrip(Surface road, Surface paint, Vector3[] centers, bool closed)
		{
			float width = HalfWidth;
			int count = centers.Length;
			Vector3[] across = new Vector3[count];
			for (int i = 0; i < count; i++)
			{
				// A closed loop repeats its first point at the end; wrap the tangent across that seam.
				int before = i - 1, after = i + 1;
				if (closed)
				{
					before = before < 0 ? count - 2 : before;
					after = after >= count ? 1 : after;
				}
				Vector3 tangent = centers[Math.Min(after, count - 1)] - centers[Math.Max(before, 0)];
				tangent.y = 0f;
				across[i] = Vector3.Cross(Vector3.up, tangent).normalized;
			}
			for (int i = 0; i + 1 < count; i++)
			{
				int next = i + 1;
				Vector3 a = centers[i];
				Vector3 b = centers[next];
				Vector3 sideA = across[i];
				Vector3 sideB = across[next];
				road.Quad(a - sideA * width, a + sideA * width, b - sideB * width, b + sideB * width);

				a.y += 0.04f;
				b.y += 0.04f;
				paint.Quad(a + sideA * (-width + 1.3f), a + sideA * (-width + 2f),
					b + sideB * (-width + 1.3f), b + sideB * (-width + 2f));
				paint.Quad(a + sideA * (width - 2f), a + sideA * (width - 1.3f),
					b + sideB * (width - 2f), b + sideB * (width - 1.3f));
			}
		}

		private static void PaintLine(Surface paint, float lineX, float lineZ)
		{
			float tileWidth = HalfWidth / 10f;
			for (int row = 0; row < 2; row++)
			{
				for (int tile = row; tile < 20; tile += 2)
				{
					float x = lineX + (row - 1) * 2f;
					float z = lineZ + (10 - tile) * tileWidth;
					paint.Quad(new Vector3(x, 0.06f, z), new Vector3(x, 0.06f, z - tileWidth),
						new Vector3(x + 2f, 0.06f, z), new Vector3(x + 2f, 0.06f, z - tileWidth));
				}
			}
		}

		internal sealed class Surface
		{
			internal readonly List<Vector3> Vertices = new List<Vector3>();
			internal readonly List<int> Triangles = new List<int>();

			internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
			{
				int index = Vertices.Count;
				Vertices.Add(a);
				Vertices.Add(b);
				Vertices.Add(c);
				Vertices.Add(d);
				Triangles.Add(index);
				Triangles.Add(index + 2);
				Triangles.Add(index + 1);
				Triangles.Add(index + 1);
				Triangles.Add(index + 2);
				Triangles.Add(index + 3);
			}
		}
	}
}
