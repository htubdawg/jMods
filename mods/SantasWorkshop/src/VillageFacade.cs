using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Builds joined storefronts around the clipped road edge, with a courtyard as an occasional frontage.</summary>
	internal static class VillageFacade
	{
		internal const int WindowLight = 9, HolidayLight = 12, CourtyardFence = 13;
		internal static readonly Color[] Palette =
		{
			new Color(0.59f, 0.17f, 0.21f), new Color(0.13f, 0.36f, 0.30f), new Color(0.23f, 0.38f, 0.52f),
			new Color(0.64f, 0.39f, 0.20f), new Color(0.45f, 0.28f, 0.43f), new Color(0.91f, 0.79f, 0.59f),
			new Color(0.22f, 0.12f, 0.12f), new Color(0.33f, 0.30f, 0.32f), new Color(0.86f, 0.93f, 1f),
			new Color(1f, 0.69f, 0.31f), new Color(0.08f, 0.24f, 0.18f), new Color(0.80f, 0.20f, 0.19f),
			new Color(0.99f, 0.88f, 0.53f), new Color(0.37f, 0.36f, 0.28f),
			new Color(0.23f, 0.43f, 0.45f), new Color(0.40f, 0.43f, 0.52f), new Color(0.52f, 0.31f, 0.24f),
		};
		private const int Cream = 5, Timber = 6, Stone = 7, Snow = 8, Pine = 10, Red = 11;
		private static readonly string[] Shops = { "BAKERY", "TOYS", "POST", "COCOA", "BELLS", "INN", "GIFTS" };
		private static readonly string[] WaterfrontShops = { "LODGE", "SKATES", "COCOA", "GIFTS", "INN" };
		private static readonly Dictionary<char, int> Letters = new Dictionary<char, int>
		{
			['A'] = 0x2bed, ['B'] = 0x6bae, ['C'] = 0x3923, ['D'] = 0x6b6e, ['E'] = 0x79a7,
			['F'] = 0x79a4, ['G'] = 0x396b, ['I'] = 0x7497, ['K'] = 0x5bad,
			['L'] = 0x4927, ['N'] = 0x5ffd, ['O'] = 0x2b6a, ['P'] = 0x6ba4,
			['R'] = 0x6bad, ['S'] = 0x388e, ['T'] = 0x7492, ['Y'] = 0x5a92,
		};

		private sealed class Joint
		{
			internal Vector3 Point, Out;
			internal readonly List<Joint> Neighbors = new List<Joint>(2);
		}

		internal static (List<TestRoute.Surface[]> Chunks, TestRoute.Surface Contact, int Shops, int Yards, int Shore) Build(bool lake)
		{
			var joints = new Dictionary<(int, int), List<Joint>>();
			var ordered = new List<Joint>();
			foreach (var edge in CourseWallPlan.Build(lake))
			{
				Joint a = Weld(edge.A, edge.OutA), b = Weld(edge.B, edge.OutB);
				if (a == b || a.Neighbors.Contains(b)) continue;
				a.Neighbors.Add(b);
				b.Neighbors.Add(a);
			}
			var visited = new HashSet<Joint>();
			var chunks = new List<TestRoute.Surface[]>();
			var contact = new TestRoute.Surface();
			int shops = 0, yards = 0, shore = 0, serial = lake ? 39 : 0;
			foreach (Joint joint in ordered)
				if (joint.Neighbors.Count == 1) Walk(joint);
			foreach (Joint joint in ordered) Walk(joint);
			return (chunks, contact, shops, yards, shore);

			Joint Weld(System.Numerics.Vector2 point, System.Numerics.Vector2 outward)
			{
				var position = new Vector3(point.X, 0f, point.Y);
				var normal = new Vector3(outward.X, 0f, outward.Y);
				int x = Mathf.FloorToInt(point.X * 50f), z = Mathf.FloorToInt(point.Y * 50f);
				for (int dx = -1; dx <= 1; dx++)
				for (int dz = -1; dz <= 1; dz++)
				{
					if (!joints.TryGetValue((x + dx, z + dz), out var group)) continue;
					foreach (Joint existing in group)
					{
						if ((position - existing.Point).sqrMagnitude >= 0.02f * 0.02f) continue;
						existing.Out += normal;
						return existing;
					}
				}
				var joint = new Joint { Point = position, Out = normal };
				if (!joints.TryGetValue((x, z), out var bucket)) joints[(x, z)] = bucket = new List<Joint>();
				bucket.Add(joint);
				ordered.Add(joint);
				return joint;
			}

			void Walk(Joint start)
			{
				if (start.Neighbors.Count == 0 || !visited.Add(start)) return;
				var chain = new List<Joint> { start };
				var arc = new List<float> { 0f };
				Joint cursor = start, previous = null;
				while (true)
				{
					Joint next = cursor.Neighbors.Find(p => p != previous);
					if (next == null || (!visited.Add(next) && next != start)) break;
					chain.Add(next);
					arc.Add(arc[arc.Count - 1] + Vector3.Distance(cursor.Point, next.Point));
					if (next == start) break;
					previous = cursor;
					cursor = next;
				}
				float length = arc[arc.Count - 1];
				if (length < 0.05f) return;
				int count = Math.Max(1, Mathf.RoundToInt(length / 29f));
				TestRoute.Surface[] surfaces = null;
				for (int bay = 0; bay < count; bay++, serial++)
				{
					if (bay % 7 == 0)
					{
						surfaces = Array.ConvertAll(new int[Palette.Length], _ => new TestRoute.Surface());
						chunks.Add(surfaces);
					}
					float begin = length * bay / count, end = length * (bay + 1) / count;
					int midpoint = arc.BinarySearch((begin + end) * 0.5f);
					if (midpoint < 0) midpoint = ~midpoint;
					Vector3 sample = chain[midpoint].Point;
					bool openShore = lake && LakeScenery.Inside(sample.x, sample.z);
					bool yard = !openShore && bay > 0 && bay < count - 1 && serial % 8 == 5;
					if (openShore) shore++; else if (yard) yards++; else shops++;
					BuildBay(surfaces, contact, chain, arc, begin, end, serial, yard, lake, openShore);
				}
			}
		}

		private static void BuildBay(TestRoute.Surface[] art, TestRoute.Surface contact, List<Joint> chain, List<float> arc,
			float start, float end, int serial, bool yard, bool lake, bool shore)
		{
			float eave = (lake ? 14f : 15.5f) + serial % 5 * 0.92f, peak = (lake ? 6.0f : 4.65f) + serial % 3 * 0.95f;
			float width = end - start;
			int paint = lake ? 14 + serial % 3 : (serial + serial / 5) % 5;
			float Roof(float u) => eave + peak * (serial % 4 == 1
				? (u is >= 0.20f and <= 0.80f ? 0.66f : 0.17f) : 1f - Mathf.Abs(u * 2f - 1f));

			var cuts = new List<float> { 0f, 0.1999f, 0.20f, 0.5f, 0.80f, 0.8001f, 1f };
			int first = arc.BinarySearch(start);
			if (first < 0) first = ~first;
			for (int i = first; i < arc.Count && arc[i] < end; i++)
				if (arc[i] > start) cuts.Add((arc[i] - start) / width);
			cuts.Sort();
			for (int i = 1; i < cuts.Count; i++)
			{
				float a = cuts[i - 1], b = cuts[i];
				if (b <= a) continue;
				if (shore)
				{
					Band(art[Stone], a, b, -0.2f, -0.2f, 0.82f, 0.82f, 0f);
					Band(contact, a, b, -0.2f, -0.2f, 1.78f, 1.78f, 0f);
					Horizontal(Snow, a, b, 0.82f, 0.82f, 0f, 2.2f);
					Panel(CourtyardFence, a, b, 1.60f, 1.78f, 0f);
					continue;
				}
				float high = yard ? 2.4f : Roof(a), highB = yard ? 2.4f : Roof(b);
				Band(art[yard ? Stone : paint], a, b, -0.2f, -0.2f, high, highB, 0f);
				Band(contact, a, b, -0.2f, -0.2f, yard ? 2.4f : 9f, yard ? 2.4f : 9f, 0f);
				Horizontal(yard ? Stone : Snow, a, b, high, highB, 0f, yard ? 1f : 10f);
				if (!yard)
				{
					Panel(Stone, a, b, -0.18f, 0.85f, -0.04f);
					Panel(Cream, a, b, 8.5f, 8.78f, -0.12f);
					Panel(Cream, a, b, eave - 0.34f, eave, -0.14f);
				}
				else
				{
					Panel(CourtyardFence, a, b, 4.22f, 4.52f, 0.04f);
					Panel(CourtyardFence, a, b, 3.0f, 3.25f, 0.04f);
				}
			}

			if (shore)
			{
				for (int i = 0; i < 3; i++)
				{
					float at = 0.09f + 0.32f * i;
					Panel(CourtyardFence, at, at + 0.024f, 0.81f, 2.12f, -0.04f);
					if (serial % 5 == 2 && i == 1)
					{
						Panel(Timber, at, at + 0.026f, 2.1f, 4.8f, -0.05f);
						Panel(WindowLight, at - 0.015f, at + 0.042f, 4.63f, 5.42f, -0.10f);
					}
				}
				var (point, outward) = Frame(0.5f);
				Vector3 dockEnd = point + outward * 62f;
				if (serial % 11 == 3 && LakeScenery.Inside(dockEnd.x, dockEnd.z) &&
					CourseLayout.Legs[CourseLayout.LakeLoop].Nearest(dockEnd.x, dockEnd.z, 0f, CourseLayout.Legs[CourseLayout.LakeLoop].Length).Error > 65f * 65f)
				{
					Horizontal(Timber, 0.24f, 0.76f, 0.55f, 0.55f, 1.9f, 62f);
					for (int i = 0; i < 5; i++)
						Horizontal(3, 0.25f + i * 0.10f, 0.29f + i * 0.10f, 0.58f, 0.58f, 2f, 61.5f);
				}
				return;
			}

			if (yard)
			{
				for (int i = 0; i < 13; i++)
				{
					float u = i / 13f;
					Panel(CourtyardFence, u, u + 0.021f, 2.4f, i % 4 == 0 ? 5.55f : 4.95f, -0.03f);
				}
				Panel(Stone, 0f, 0.075f, 0.8f, 6.05f, -0.12f);
				Panel(Stone, 0.925f, 1f, 0.8f, 6.05f, -0.12f);
				Panel(WindowLight, 0.019f, 0.054f, 6.02f, 7.0f, -0.13f);
				Panel(WindowLight, 0.946f, 0.981f, 6.02f, 7.0f, -0.13f);
				Tree(0.28f, 5f, 10.5f);
				Tree(0.70f, 7.5f, 13f);
				return;
			}
			Return(0f);
			Return(1f);
			Panel(Cream, 0f, 0.045f, 0.85f, eave, -0.16f);
			Panel(Cream, 0.955f, 1f, 0.85f, eave, -0.16f);

			bool inn = serial % Shops.Length == 5;
			float door = inn ? 0.19f : 0.5f;
			Panel(Timber, door - 0.086f, door + 0.086f, 0.75f, 7.48f, -0.09f);
			Panel(Cream, door - 0.073f, door + 0.073f, 0.87f, 7.24f, -0.12f);
			Panel(paint, door - 0.060f, door + 0.060f, 0.97f, 7.07f, -0.14f);
			Window(door, 0.082f, 4.24f, 6.65f, -0.19f);
			Panel(HolidayLight, door + 0.029f, door + 0.042f, 3.04f, 3.36f, -0.20f);
			Window(inn ? 0.57f : 0.233f, inn ? 0.45f : 0.26f, 2.1f, 7.15f, -0.15f);
			if (!inn) Window(0.767f, 0.26f, 2.1f, 7.15f, -0.15f);

			float upper = 11.6f;
			int upperWindows = serial % 4 == 1 ? 2 : 3;
			for (int i = 0; i < upperWindows; i++)
			{
				float u = upperWindows == 2 ? 0.31f + 0.38f * i : 0.22f + 0.28f * i;
				float half = upperWindows == 2 ? 0.097f : 0.064f;
				Window(u, 2f * half, upper, eave - 1.16f, -0.12f);
				Panel(Cream, u - half - 0.028f, u + half + 0.028f, upper - 0.23f, upper + 0.04f, -0.25f);
				Panel(paint, u - half - 0.042f, u - half - 0.014f, upper + 0.08f, eave - 1.16f, -0.21f);
				Panel(paint, u + half + 0.014f, u + half + 0.042f, upper + 0.08f, eave - 1.16f, -0.21f);
			}

			Panel(Timber, 0.195f, 0.805f, 8.98f, 10.82f, -0.13f);
			string[] shopNames = lake ? WaterfrontShops : Shops;
			Sign(shopNames[serial % shopNames.Length]);
			Wreath(eave + 1.7f);
			if (serial % 3 == 0)
			{
				for (int k = 0; k < 12; k++)
					Horizontal(k % 2 == 0 ? Red : Cream, 0.07f + k * 0.86f / 12f, 0.07f + (k + 1) * 0.86f / 12f,
						8.13f, 8.13f, -1.45f, 0f, 0.8f);
			}
			for (int i = 0; i < 14; i++)
			{
				float a = 0.045f + i * 0.065f, b = a + 0.065f;
				float ya = eave - 0.45f - 0.65f * Mathf.Sin(a * Mathf.PI), yb = eave - 0.45f - 0.65f * Mathf.Sin(b * Mathf.PI);
				Band(art[Pine], a, b, ya - 0.28f, yb - 0.28f, ya + 0.25f, yb + 0.25f, -0.24f);
				Panel(i % 3 == 0 ? Red : HolidayLight, a + 0.024f, a + 0.040f, ya - 0.41f, ya - 0.16f, -0.29f);
			}

			void Window(float u, float w, float bottom, float top, float d)
			{
				Panel(Timber, u - w * 0.5f - 0.010f, u + w * 0.5f + 0.010f, bottom - 0.17f, top + 0.17f, d);
				Panel(WindowLight, u - w * 0.5f, u + w * 0.5f, bottom, top, d - 0.035f);
				Panel(Timber, u - 0.004f, u + 0.004f, bottom, top, d - 0.07f);
				Panel(Timber, u - w * 0.5f, u + w * 0.5f, (bottom + top) * 0.5f, (bottom + top) * 0.5f + 0.14f, d - 0.07f);
			}

			void Sign(string name)
			{
				var (a, outward) = Frame(0.42f);
				var (b, _) = Frame(0.58f);
				bool backwards = Vector3.Dot(Vector3.Cross(Vector3.up, b - a), outward) > 0f;
				float cell = 0.019f, left = 0.5f - name.Length * 2f * cell;
				for (int i = 0; i < name.Length; i++)
				{
					int bits = Letters[name[i]];
					for (int row = 0; row < 5; row++)
					for (int col = 0; col < 3; col++)
					{
						if ((bits & (1 << (14 - row * 3 - col))) == 0) continue;
						float u = left + ((backwards ? name.Length - 1 - i : i) * 4 + (backwards ? 2 - col : col)) * cell;
						Panel(Cream, u, u + cell * 0.92f, 10.32f - row * 0.29f, 10.60f - row * 0.29f, -0.18f);
					}
				}
			}

			void Wreath(float height)
			{
				var (center, outward) = Frame(0.5f);
				center += Vector3.up * height - outward * 0.18f;
				Vector3 right = Vector3.Cross(Vector3.up, outward);
				for (int i = 0; i < 12; i++)
				{
					Vector3 a = Radial(i), b = Radial(i + 1);
					art[i % 4 == 0 ? 1 : Pine].Quad(center + b * 0.64f, center + a * 0.64f, center + b * 1.35f, center + a * 1.35f);
				}
				Panel(Red, 0.48f, 0.52f, height - 1.4f, height - 0.74f, -0.25f);

				Vector3 Radial(int i) => right * Mathf.Cos(i * Mathf.PI / 6f) + Vector3.up * Mathf.Sin(i * Mathf.PI / 6f);
			}

			void Tree(float u, float inset, float height)
			{
				var (center, outward) = Frame(u);
				center += outward * inset;
				for (int tier = 0; tier < 3; tier++)
				for (int j = 0; j < 8; j++)
				{
					float a = j * Mathf.PI / 4f, b = (j + 1) * Mathf.PI / 4f;
					float radius = height * (0.30f - tier * 0.07f);
					var basePoint = center + Vector3.up * (height * (0.15f + tier * 0.22f));
					var top = basePoint + Vector3.up * (height * 0.43f);
					art[j % 4 == 0 ? Pine : 1].Quad(basePoint + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius,
						basePoint + new Vector3(Mathf.Cos(b), 0f, Mathf.Sin(b)) * radius, top, top);
				}
				Vector3 right = Vector3.Cross(Vector3.up, outward);
				for (int row = 0; row < 4; row++)
				for (int col = -2; col <= 2; col++)
				{
					var lamp = center - outward * (height * (0.32f - 0.055f * row)) + Vector3.up * (height * (0.28f + 0.18f * row)) +
						right * col * (0.85f - row * 0.14f);
					art[(row + col) % 3 == 0 ? Red : HolidayLight].Quad(lamp - right * 0.14f, lamp + right * 0.14f,
						lamp - right * 0.14f + Vector3.up * 0.31f, lamp + right * 0.14f + Vector3.up * 0.31f);
				}
			}

			(Vector3 Point, Vector3 Out) Frame(float u)
			{
				float distance = u <= 0f ? start : u >= 1f ? end : start + u * width;
				int i = arc.BinarySearch(distance);
				if (i >= 0) return (chain[i].Point, chain[i].Out.normalized);
				i = ~i;
				float t = (distance - arc[i-1]) / (arc[i] - arc[i-1]);
				return (Vector3.Lerp(chain[i-1].Point, chain[i].Point, t), Vector3.Lerp(chain[i-1].Out, chain[i].Out, t).normalized);
			}

			void Panel(int material, float a, float b, float low, float high, float depth)
			{
				// Follow every curb vertex so wide windows and signboards stay in front of the wall around a bend.
				int i = arc.BinarySearch(start + a * width);
				if (i < 0) i = ~i;
				for (; i < arc.Count; i++)
				{
					float u = (arc[i] - start) / width;
					if (u >= b) break;
					if (u <= a) continue;
					Band(art[material], a, u, low, low, high, high, depth);
					a = u;
				}
				Band(art[material], a, b, low, low, high, high, depth);
			}

			void Band(TestRoute.Surface surface, float a, float b, float loA, float loB, float hiA, float hiB, float d)
			{
				var (p, po) = Frame(a);
				var (q, qo) = Frame(b);
				bool flip = Vector3.Dot(Vector3.Cross(Vector3.up, q - p), po + qo) > 0f;
				p += po * d;
				q += qo * d;
				Vector3 x = p + Vector3.up * loA, y = q + Vector3.up * loB, z = p + Vector3.up * hiA, w = q + Vector3.up * hiB;
				if (flip) surface.Quad(y, x, w, z); else surface.Quad(x, y, z, w);
			}

			void Horizontal(int material, float a, float b, float ya, float yb, float front, float back, float pitch = 0f)
			{
				var (p, po) = Frame(a);
				var (q, qo) = Frame(b);
				bool flip = Vector3.Dot(Vector3.Cross(Vector3.up, q - p), po + qo) > 0f;
				p += Vector3.up * ya;
				q += Vector3.up * yb;
				var x = p + po * front;
				var y = q + qo * front;
				var z = p + po * back + Vector3.up * pitch;
				var w = q + qo * back + Vector3.up * pitch;
				if (flip) art[material].Quad(x, y, z, w); else art[material].Quad(y, x, w, z);
			}

			void Return(float u)
			{
				var (p, outward) = Frame(u);
				var q = p + outward * 10f;
				var top = Vector3.up * Roof(u);
				art[Timber].Quad(p, q, p + top, q + top);
				art[Timber].Quad(q, p, q + top, p + top);
			}
		}
	}
}
