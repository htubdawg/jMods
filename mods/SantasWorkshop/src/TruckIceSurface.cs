using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Clips short ice strips against the actual asphalt triangles, including both arms of a junction.</summary>
	internal sealed class TruckIceSurface
	{
		private const float CellSize = 32f;
		private readonly Dictionary<(int X, int Z), List<int>> cells = new Dictionary<(int, int), List<int>>();
		private readonly Vector2[] asphalt;
		private readonly HashSet<int> visited = new HashSet<int>();
		private readonly List<Vector2> clipped = new List<Vector2>(8);
		private readonly List<Vector2> scratch = new List<Vector2>(8);
		private readonly List<Vector2> triangles = new List<Vector2>(128);

		internal TruckIceSurface(TestRoute.Surface road)
		{
			asphalt = new Vector2[road.Triangles.Count];
			for (int i = 0; i < asphalt.Length; i += 3)
			{
				Vector2 a = Ground(road.Vertices[road.Triangles[i]]);
				Vector2 b = Ground(road.Vertices[road.Triangles[i + 1]]);
				Vector2 c = Ground(road.Vertices[road.Triangles[i + 2]]);
				asphalt[i] = a;
				asphalt[i + 1] = b;
				asphalt[i + 2] = c;
				var (min, max) = Limits(a, b, c);
				for (int x = Cell(min.x); x <= Cell(max.x); x++)
				for (int z = Cell(min.y); z <= Cell(max.y); z++)
				{
					if (!cells.TryGetValue((x, z), out List<int> list))
					{
						cells.Add((x, z), list = new List<int>());
					}
					list.Add(i);
				}
			}
		}

		internal Vector2[] ClipStrip(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
		{
			triangles.Clear();
			ClipTriangle(a, c, b);
			ClipTriangle(b, c, d);
			return triangles.ToArray();
		}

		private void ClipTriangle(Vector2 a, Vector2 b, Vector2 c)
		{
			if (Cross(b - a, c - a) > 0f) (b, c) = (c, b);
			var (min, max) = Limits(a, b, c);
			visited.Clear();
			for (int x = Cell(min.x); x <= Cell(max.x); x++)
			for (int z = Cell(min.y); z <= Cell(max.y); z++)
			{
				if (!cells.TryGetValue((x, z), out List<int> list)) continue;
				foreach (int i in list)
				{
					if (!visited.Add(i)) continue;
					Vector2 first = asphalt[i], second = asphalt[i + 1], third = asphalt[i + 2];
					var (roadMin, roadMax) = Limits(first, second, third);
					if (roadMax.x < min.x || roadMin.x > max.x || roadMax.y < min.y || roadMin.y > max.y) continue;
					clipped.Clear();
					clipped.Add(a);
					clipped.Add(b);
					clipped.Add(c);
					ClipEdge(clipped, scratch, first, second);
					ClipEdge(scratch, clipped, second, third);
					ClipEdge(clipped, scratch, third, first);
					for (int j = 2; j < scratch.Count; j++)
					{
						Vector2 origin = scratch[0], prior = scratch[j - 1], next = scratch[j];
						if (Cross(prior - origin, next - origin) >= -0.0001f) continue;
						triangles.Add(origin);
						triangles.Add(prior);
						triangles.Add(next);
					}
				}
			}
		}

		private static void ClipEdge(List<Vector2> input, List<Vector2> output, Vector2 first, Vector2 last)
		{
			output.Clear();
			if (input.Count == 0) return;
			Vector2 edge = last - first;
			Vector2 previous = input[input.Count - 1];
			float before = Cross(edge, previous - first);
			foreach (Vector2 point in input)
			{
				float after = Cross(edge, point - first);
				if ((before <= 0f) != (after <= 0f))
				{
					output.Add(previous + (point - previous) * (before / (before - after)));
				}
				if (after <= 0f) output.Add(point);
				previous = point;
				before = after;
			}
		}

		internal static bool Covers(Vector2 point, Vector2[] patch)
		{
			for (int i = 0; i < patch.Length; i += 3)
			{
				Vector2 a = patch[i], b = patch[i + 1], c = patch[i + 2];
				if (Cross(b - a, point - a) <= 0f && Cross(c - b, point - b) <= 0f && Cross(a - c, point - c) <= 0f)
				{
					return true;
				}
			}
			return false;
		}

		internal static Vector2 Ground(Vector3 point) => new Vector2(point.x, point.z);
		private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
		private static int Cell(float coordinate) => (int)Math.Floor(coordinate / CellSize);
		private static (Vector2 Min, Vector2 Max) Limits(Vector2 a, Vector2 b, Vector2 c) =>
			(new Vector2(Math.Min(a.x, Math.Min(b.x, c.x)), Math.Min(a.y, Math.Min(b.y, c.y))),
			 new Vector2(Math.Max(a.x, Math.Max(b.x, c.x)), Math.Max(a.y, Math.Max(b.y, c.y))));
	}
}
