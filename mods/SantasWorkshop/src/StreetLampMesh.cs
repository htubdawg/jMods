using System.Collections.Generic;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// The decorated street lamp that lines the North Pole and Village kerbs: an iron lantern post with a pine wreath turned toward
	/// approaching traffic, a red ribbon spiral and a string of warm bulbs. Copied from HalfGripOpenWorld's <c>StreetLampMesh</c>
	/// and <c>SignalMesh.Builder</c> (branch <c>gpt-christmas-branch</c>, commit <c>e3abf22</c>); the plain lamp and its seasonal trim
	/// are one model here, since this track is always Christmas. Managed maths only (no native Unity calls), so the route check
	/// can build it and write it out for the preview. Local +Z points across the road from the kerb; the foot is at the origin.
	/// </summary>
	internal static class StreetLampMesh
	{
		internal const float PostHeight = 15.8f, PoleRadius = 0.33f;

		internal static readonly Color32[] Palette =
		{
			new Color32(42, 48, 46, 255), new Color32(91, 75, 48, 255),
			new Color32(21, 76, 42, 255), new Color32(45, 113, 58, 255),
			new Color32(191, 32, 47, 255), new Color32(135, 25, 39, 255),
		};

		/// <summary>The warm glow of the lantern glass and the bulbs (Open World's <c>ChristmasMesh.Colours[Lamps]</c>).</summary>
		internal static readonly Color32 Bulb = new Color32(255, 204, 92, 255);

		private const int Iron = 0, Brass = 1, Pine = 2, Tips = 3, Red = 4, Fold = 5;
		private const float BaseRadius = 0.62f;

		/// <summary>The coloured surfaces (palette texture) and the glowing glass and bulbs (one plain emissive colour).</summary>
		internal static (Builder Body, Builder Lamps) Build()
		{
			var body = new Builder();
			var lamps = new Builder();
			Wreath(body);
			// Turn the wreath toward traffic approaching along this kerb.
			for (int i = 0; i < body.V.Count; i++)
			{
				Vector3 vertex = body.V[i], normal = body.N[i];
				body.V[i] = new Vector3(-vertex.z, vertex.y, vertex.x);
				body.N[i] = new Vector3(-normal.z, normal.y, normal.x);
			}
			Spiral(body, lamps);
			body.Tube(Vector3.down * 0.35f, Vector3.up * 0.45f, BaseRadius, BaseRadius, Uv(Iron));
			body.Tube(Vector3.zero, Vector3.up * 2.1f, 0.50f, 0.33f, Uv(Iron));
			body.Tube(Vector3.up * 2.1f, Vector3.up * 13.4f, 0.32f, 0.24f, Uv(Iron));
			body.Tube(Vector3.up * 12.9f, Vector3.up * 13.6f, 0.25f, 0.57f, Uv(Brass));
			lamps.Tube(Vector3.up * 13.56f, Vector3.up * 15.15f, 0.52f, 0.78f, Vector2.zero);
			body.Tube(Vector3.up * 15.1f, Vector3.up * 15.3f, 0.91f, 0.91f, Uv(Iron));
			body.Tube(Vector3.up * 15.29f, Vector3.up * PostHeight, 0.89f, 0.13f, Uv(Iron));
			return (body, lamps);
		}

		private static Vector2 Uv(int colour) => new Vector2((colour + 0.5f) / Palette.Length, 0.5f);

		private static void Wreath(Builder body)
		{
			Vector3 centre = new Vector3(0, 11.4f, 0.50f);
			const int segments = 20, sides = 6;
			for (int i = 0; i < segments; i++)
			{
				float a = i * 2 * Mathf.PI / segments, b = (i + 1) * 2 * Mathf.PI / segments;
				for (int j = 0; j < sides; j++)
				{
					float c = j * 2 * Mathf.PI / sides, d = (j + 1) * 2 * Mathf.PI / sides;
					int next = (i + 1) % segments;
					Vector3 p = Branch(centre, a, c, i), q = Branch(centre, b, c, next);
					Vector3 r = Branch(centre, b, d, next), s = Branch(centre, a, d, i);
					float mid = (c + d) * 0.5f, around = (a + b) * 0.5f;
					Vector3 normal = new Vector3(Mathf.Cos(around) * Mathf.Cos(mid), Mathf.Sin(around) * Mathf.Cos(mid), Mathf.Sin(mid));
					body.Quad(p, q, r, s, normal, Uv((i + j) % 3 == 0 ? Tips : Pine));
				}
			}

			Vector3 knot = centre + new Vector3(0, 1.16f, 0.47f);
			for (int side = -1; side <= 1; side += 2)
			{
				Vector3 upper = knot + new Vector3(side * 0.62f, 0.36f, 0.04f);
				Vector3 lower = knot + new Vector3(side * 0.65f, -0.19f, 0.04f);
				Vector3 crease = knot + new Vector3(side * 0.35f, 0.06f, 0.22f);
				body.Tri(knot, upper, crease, Vector3.forward, Uv(Red));
				body.Tri(upper, lower, crease, Vector3.forward, Uv(Fold));
				body.Tri(lower, knot, crease, Vector3.forward, Uv(Red));
				body.Tri(knot, lower, upper, Vector3.back, Uv(Fold));
				Vector3 tail = knot + new Vector3(side * 0.12f, -0.17f, 0.03f);
				body.Quad(tail, tail + new Vector3(side * 0.20f, 0, 0),
					tail + new Vector3(side * 0.32f, -0.57f, 0.08f), tail + new Vector3(side * 0.08f, -0.63f, 0.09f), Vector3.forward, Uv(Red));
			}
			body.Box(knot, Vector3.right, Vector3.up, Vector3.forward, 0.16f, 0.14f, 0.1f, Uv(Red));
		}

		private static Vector3 Branch(Vector3 centre, float angle, float around, int index)
		{
			float radius = 0.99f + (0.24f + 0.045f * (index % 3)) * Mathf.Cos(around);
			return centre + new Vector3(radius * Mathf.Cos(angle), radius * Mathf.Sin(angle), 0.36f * Mathf.Sin(around));
		}

		private static void Spiral(Builder body, Builder lamps)
		{
			const int steps = 60;
			for (int i = 0; i < steps; i++)
			{
				Vector3 a = Wrap(i, steps, 0, 0.045f), b = Wrap(i + 1, steps, 0, 0.045f);
				Vector3 n = new Vector3(a.x + b.x, 0, a.z + b.z).normalized;
				Vector3 band = Vector3.up * 0.15f;
				body.Quad(a - band, b - band, b + band, a + band, n, Uv(i % 12 < 3 ? Fold : Red));

				Vector3 c = Wrap(i, steps, Mathf.PI, 0.037f), d = Wrap(i + 1, steps, Mathf.PI, 0.037f);
				n = new Vector3(c.x + d.x, 0, c.z + d.z).normalized;
				Vector3 wire = Vector3.up * 0.026f;
				body.Quad(c - wire, d - wire, d + wire, c + wire, n, Uv(Pine));
				if (i % 2 == 0)
				{
					Vector3 bulb = c + n * 0.045f;
					lamps.Box(bulb, Vector3.Cross(Vector3.up, n), Vector3.up, n, 0.086f, 0.11f, 0.08f, Vector2.zero);
				}
			}
		}

		private static Vector3 Wrap(int step, int steps, float phase, float offset)
		{
			float t = step / (float)steps, angle = t * 10 * Mathf.PI + phase;
			float radius = Mathf.Lerp(0.32f, 0.25f, t) + offset;
			return new Vector3(Mathf.Cos(angle) * radius, Mathf.Lerp(2.2f, 12.65f, t), Mathf.Sin(angle) * radius);
		}

		/// <summary>A mesh being built in the lamp's frame (Open World's <c>SignalMesh.Builder</c>, the parts this lamp uses).</summary>
		internal sealed class Builder
		{
			public readonly List<Vector3> V = new List<Vector3>();
			public readonly List<Vector3> N = new List<Vector3>();
			public readonly List<Vector2> Uv = new List<Vector2>();
			public readonly List<int> T = new List<int>();

			/// <summary>A flat quad a b c d (round its edge either way), facing <paramref name="n"/>.</summary>
			public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, Vector2 uv)
			{
				int i = V.Count;
				V.Add(a);
				V.Add(b);
				V.Add(c);
				V.Add(d);
				for (int k = 0; k < 4; k++)
				{
					N.Add(n);
					Uv.Add(uv);
				}
				// Unity draws a triangle's face whose corners go clockwise as seen: cross(b - a, c - a) toward the viewer.
				if (Vector3.Dot(Vector3.Cross(b - a, c - a), n) >= 0f)
				{
					T.Add(i); T.Add(i + 1); T.Add(i + 2);
					T.Add(i); T.Add(i + 2); T.Add(i + 3);
				}
				else
				{
					T.Add(i); T.Add(i + 2); T.Add(i + 1);
					T.Add(i); T.Add(i + 3); T.Add(i + 2);
				}
			}

			/// <summary>A flat triangle a b c facing <paramref name="n"/>.</summary>
			public void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 n, Vector2 uv)
			{
				int i = V.Count;
				V.Add(a);
				V.Add(b);
				V.Add(c);
				for (int k = 0; k < 3; k++)
				{
					N.Add(n);
					Uv.Add(uv);
				}
				if (Vector3.Dot(Vector3.Cross(b - a, c - a), n) >= 0f)
				{
					T.Add(i); T.Add(i + 1); T.Add(i + 2);
				}
				else
				{
					T.Add(i); T.Add(i + 2); T.Add(i + 1);
				}
			}

			/// <summary>A box round <paramref name="c"/>, its half sizes along the unit axes u, v, w.</summary>
			public void Box(Vector3 c, Vector3 u, Vector3 v, Vector3 w, float hu, float hv, float hw, Vector2 uv)
			{
				Vector3 a = u * hu, b = v * hv, d = w * hw;
				Quad(c + a - b - d, c + a + b - d, c + a + b + d, c + a - b + d, u, uv);
				Quad(c - a - b - d, c - a - b + d, c - a + b + d, c - a + b - d, -u, uv);
				Quad(c - a + b - d, c - a + b + d, c + a + b + d, c + a + b - d, v, uv);
				Quad(c - a - b - d, c + a - b - d, c + a - b + d, c - a - b + d, -v, uv);
				Quad(c - a - b + d, c + a - b + d, c + a + b + d, c - a + b + d, w, uv);
				Quad(c - a - b - d, c - a + b - d, c + a + b - d, c + a - b - d, -w, uv);
			}

			/// <summary>A tapered eight-sided tube from <paramref name="p0"/> (radius r0) to <paramref name="p1"/> (r1), capped at p1.</summary>
			public void Tube(Vector3 p0, Vector3 p1, float r0, float r1, Vector2 uv)
			{
				Vector3 axis = (p1 - p0).normalized;
				Vector3 s = Vector3.Cross(axis, Mathf.Abs(axis.y) > 0.9f ? Vector3.right : Vector3.up).normalized, t = Vector3.Cross(axis, s);
				const int sides = 8;
				for (int k = 0; k < sides; k++)
				{
					float a0 = k * Mathf.PI * 2f / sides, a1 = (k + 1) * Mathf.PI * 2f / sides, am = (a0 + a1) * 0.5f;
					Vector3 e0 = s * Mathf.Cos(a0) + t * Mathf.Sin(a0), e1 = s * Mathf.Cos(a1) + t * Mathf.Sin(a1), n = s * Mathf.Cos(am) + t * Mathf.Sin(am);
					Quad(p0 + e0 * r0, p0 + e1 * r0, p1 + e1 * r1, p1 + e0 * r1, n, uv);
				}
				Disc(p1, axis, r1, sides, uv);
			}

			/// <summary>A flat disc round <paramref name="c"/> facing <paramref name="n"/>.</summary>
			public void Disc(Vector3 c, Vector3 n, float r, int sides, Vector2 uv)
			{
				Vector3 s = Vector3.Cross(n, Mathf.Abs(n.y) > 0.9f ? Vector3.right : Vector3.up).normalized, t = Vector3.Cross(n, s);
				int i = V.Count;
				V.Add(c);
				N.Add(n);
				Uv.Add(uv);
				for (int k = 0; k < sides; k++)
				{
					float a = k * Mathf.PI * 2f / sides;
					V.Add(c + (s * Mathf.Cos(a) + t * Mathf.Sin(a)) * r);
					N.Add(n);
					Uv.Add(uv);
				}
				Vector3 p = V[i + 1] - c, q = V[i + 2] - c;
				bool clockwise = Vector3.Dot(Vector3.Cross(p, q), n) >= 0f;
				for (int k = 0; k < sides; k++)
				{
					int a = i + 1 + k, b = i + 1 + (k + 1) % sides;
					T.Add(i);
					T.Add(clockwise ? a : b);
					T.Add(clockwise ? b : a);
				}
			}
		}
	}
}
