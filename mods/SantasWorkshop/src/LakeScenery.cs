using System;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Visual ice within the Frozen Lake circuit, inset from the roadway and its off-road shoulder.</summary>
	internal static class LakeScenery
	{
		internal static readonly Color[] Palette =
		{
			new Color(0.19f, 0.36f, 0.49f), new Color(0.23f, 0.43f, 0.55f), new Color(0.25f, 0.46f, 0.57f),
			new Color(0.36f, 0.55f, 0.65f), new Color(0.52f, 0.72f, 0.81f),
		};
		private const float Inset = 53f, Cell = 30f;
		private const float SurfaceY = TestRoute.SnowHeight + 0.065f;
		private static readonly CourseLeg Lake = CourseLayout.Legs[CourseLayout.LakeLoop];

		internal static bool Inside(float x, float z)
		{
			bool inside = false;
			for (int i = 1; i < Lake.X.Length; i++)
			{
				float a = Lake.Z[i - 1], b = Lake.Z[i];
				if ((a > z) != (b > z) && x < Lake.X[i - 1] + (z - a) * (Lake.X[i] - Lake.X[i - 1]) / (b - a))
					inside = !inside;
			}
			return inside;
		}

		internal static TestRoute.Surface[] Build()
		{
			var surfaces = Array.ConvertAll(new int[Palette.Length], _ => new TestRoute.Surface());
			float minX = Lake.X[0], minZ = Lake.Z[0], maxX = minX, maxZ = minZ;
			for (int i = 1; i < Lake.X.Length; i++)
			{
				minX = Math.Min(minX, Lake.X[i]); maxX = Math.Max(maxX, Lake.X[i]);
				minZ = Math.Min(minZ, Lake.Z[i]); maxZ = Math.Max(maxZ, Lake.Z[i]);
			}
			int columns = Mathf.CeilToInt((maxX - minX) / Cell) + 1, rows = Mathf.CeilToInt((maxZ - minZ) / Cell) + 1;
			var grid = new Vector3[columns, rows];
			var shoreDistance = new float[columns, rows];
			for (int x = 0; x < columns; x++)
			for (int z = 0; z < rows; z++)
			{
				float px = minX + x * Cell, pz = minZ + z * Cell;
				float d = Mathf.Sqrt(Lake.Nearest(px, pz, 0f, Lake.Length).Error);
				grid[x, z] = new Vector3(px, SurfaceY, pz);
				shoreDistance[x, z] = (Inside(px, pz) ? d : -d) - Inset;
			}

			var polygon = new Vector3[4];
			for (int x = 1; x < columns; x++)
			for (int z = 1; z < rows; z++)
			{
				Vector3 a = grid[x - 1, z - 1], b = grid[x, z - 1], c = grid[x - 1, z], d = grid[x, z];
				float fa = shoreDistance[x - 1, z - 1], fb = shoreDistance[x, z - 1], fc = shoreDistance[x - 1, z], fd = shoreDistance[x, z];
				int shade = Mathf.Sin(x * 0.34f + z * 0.58f) + Mathf.Sin(z * 0.37f - x * 0.28f) > 0.45f ? 1 : 0;
				Triangle(a, b, c, fa, fb, fc, shade);
				Triangle(b, d, c, fb, fd, fc, (x * 7 + z * 13) % 23 == 0 ? 2 : shade);
				if (fa > 24f && fb > 24f && fc > 24f && fd > 24f && (x * 11 + z * 17) % 31 == 0)
				{
					Vector3 start = a + Vector3.up * 0.018f, join = Vector3.Lerp(a, d, 0.53f) + Vector3.up * 0.018f;
					Vector3 end = Vector3.Lerp(b, d, 0.70f) + Vector3.up * 0.018f;
					surfaces[4].Quad(start, start + Vector3.right * 0.35f, join, join + Vector3.right * 0.35f);
					surfaces[4].Quad(join, join + Vector3.right * 0.35f, end, end + Vector3.right * 0.35f);
				}
			}
			return surfaces;

			void Triangle(Vector3 a, Vector3 b, Vector3 c, float fa, float fb, float fc, int shade)
			{
				int count = 0;
				Clip(a, b, fa, fb); Clip(b, c, fb, fc); Clip(c, a, fc, fa);
				if (count < 3) return;
				TestRoute.Surface ice = surfaces[Math.Min(fa, Math.Min(fb, fc)) < 18f ? 3 : shade];
				ice.Quad(polygon[0], polygon[1], polygon[2], polygon[2]);
				if (count == 4) ice.Quad(polygon[0], polygon[2], polygon[3], polygon[3]);

				void Clip(Vector3 from, Vector3 to, float f, float t)
				{
					if (f >= 0f) polygon[count++] = from;
					if ((f >= 0f) != (t >= 0f)) polygon[count++] = Vector3.Lerp(from, to, f / (f - t));
				}
			}
		}
	}
}
