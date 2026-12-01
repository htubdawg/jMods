using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// A guard rail panel's meshes (<see cref="GuardRailView"/> draws them), built apart from Unity's objects so meshcheck can check them:
	/// the W-beam and the posts in the panel's own frame (x toward the road or away, as <see cref="Toward"/>; y up from the road edge at
	/// its start; z along it). Every face has its own vertices and its normal worked out here: the beam is seen from both sides, and
	/// two faces sharing vertices back to back had their normals cancel to zero in Unity's RecalculateNormals, NaN in the lighting, and
	/// the whole rail blew up white through the bloom (the owner's screenshot, 0.35.0; the median's K-rail once did the same).
	/// </summary>
	internal static class GuardRailMesh
	{
		/// <summary>The W-beam's profile from its top flange down (height over the road edge, depth toward the road from the rail's face): two peaks facing the traffic and a valley between (12 in deep, its top at 31 in, about 0.8 m).</summary>
		internal static readonly Vector2[] Profile =
		{
			new Vector2(2.63f, -0.10f), new Vector2(2.50f, 0.0f), new Vector2(2.12f, -0.27f), new Vector2(1.74f, 0.0f), new Vector2(1.60f, -0.10f),
		};
		/// <summary>The posts (W6x9, 6 in square): their middle's depth behind the face, half their size, how far into the ground they are drawn, their top.</summary>
		internal const float PostDepth = -0.52f, PostHalf = 0.25f, PostBelow = 3f, PostTop = 2.55f;
		/// <summary>How far a turned-down end flares away from the road at its tip.</summary>
		internal const float Flare = 1.5f;

		/// <summary>One mesh's lists.</summary>
		internal sealed class Part
		{
			public readonly List<Vector3> V = new List<Vector3>(), N = new List<Vector3>();
			public readonly List<int> T = new List<int>();

			/// <summary>A quad a, b, c, d (a-b one edge, c-d the other, as <see cref="RoadMesh.Mesher"/>'s) facing <paramref name="toward"/>, with its own four vertices.</summary>
			public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 toward)
			{
				Vector3 n = Vector3.Cross(b - a, c - a);
				if (n.sqrMagnitude < 1e-10f)
				{
					n = Vector3.Cross(d - b, c - b);
				}
				if (n.sqrMagnitude < 1e-10f)
				{
					return;
				}
				n = n.normalized;
				bool flip = Vector3.Dot(n, toward) < 0f;
				if (flip)
				{
					n = -n;
				}
				int i = V.Count;
				V.Add(a);
				V.Add(b);
				V.Add(c);
				V.Add(d);
				for (int k = 0; k < 4; k++)
				{
					N.Add(n);
				}
				// Wound as RoadMesh's (Unity is left-handed: a front face's (b - a) x (c - a) points out along its normal).
				if (flip)
				{
					T.AddRange(new[] { i, i + 2, i + 1, i + 2, i + 3, i + 1 });
				}
				else
				{
					T.AddRange(new[] { i, i + 1, i + 2, i + 2, i + 1, i + 3 });
				}
			}
		}

		/// <summary>How high the beam stands at fraction <paramref name="f"/> along piece <paramref name="p"/> (1 full height; a turned-down end sinks to 0 at its tip).</summary>
		internal static float Height(GuardRails.Piece p, float f) => p.EndA ? Mathf.Clamp01(f * 1.25f) : p.EndB ? Mathf.Clamp01((1f - f) * 1.25f) : 1f;

		/// <summary>How far a turned-down end flares away from the road at fraction <paramref name="f"/>.</summary>
		internal static float Out(GuardRails.Piece p, float f) => p.EndA ? Flare * (1f - f) * (1f - f) : p.EndB ? Flare * f * f : 0f;

		/// <summary>Piece <paramref name="p"/>'s beam and posts in its frame: <paramref name="len"/> long, rising <paramref name="rise"/>, the road on side <paramref name="toward"/> (+1 local x).</summary>
		internal static void Build(GuardRails.Piece p, float len, float rise, float toward, out Part beam, out Part posts)
		{
			beam = new Part();
			posts = new Part();
			int steps = p.EndA || p.EndB ? 6 : 1;
			Vector3 road = new Vector3(toward, 0f, 0f);
			Vector3[] prev = null;
			for (int k = 0; k <= steps; k++)
			{
				float f = k / (float)steps, h = Height(p, f), z = f * len, y0 = rise * f;
				Vector3[] ring = new Vector3[Profile.Length];
				for (int j = 0; j < Profile.Length; j++)
				{
					// A turned-down end's beam keeps its shape as it sinks: the whole profile lowered toward the ground.
					Vector2 q = Profile[j];
					ring[j] = new Vector3(toward * (q.y - Out(p, f)), y0 + q.x - (1f - h) * Profile[0].x, z);
				}
				if (prev != null)
				{
					for (int j = 0; j + 1 < Profile.Length; j++)
					{
						// Both faces, each with its own vertices: the traffic's side and the field's.
						beam.Quad(prev[j], ring[j], prev[j + 1], ring[j + 1], road);
						beam.Quad(prev[j], ring[j], prev[j + 1], ring[j + 1], -road);
					}
				}
				prev = ring;
			}
			List<float> at = new List<float> { 0f, 0.5f };
			if (p.EndB)
			{
				at.Add(1f);
			}
			foreach (float f in at)
			{
				float top = PostTop * Height(p, f) - (1f - Height(p, f)) * 0.3f;
				if (top < 0.5f)
				{
					continue;
				}
				Box(posts, new Vector3(toward * (PostDepth - Out(p, f)), rise * f, Mathf.Clamp(f * len, PostHalf, len - PostHalf)), PostHalf, -PostBelow, top);
			}
		}

		/// <summary>A square post about <paramref name="c"/> (its foot's middle), from <paramref name="y0"/> to <paramref name="y1"/> over it: four sides and a top.</summary>
		private static void Box(Part m, Vector3 c, float half, float y0, float y1)
		{
			Vector3[] corner = { new Vector3(-half, 0f, -half), new Vector3(half, 0f, -half), new Vector3(half, 0f, half), new Vector3(-half, 0f, half) };
			for (int k = 0; k < 4; k++)
			{
				Vector3 a = c + corner[k], b = c + corner[(k + 1) % 4];
				Vector3 outward = (corner[k] + corner[(k + 1) % 4]) * 0.5f;
				m.Quad(a + Vector3.up * y0, b + Vector3.up * y0, a + Vector3.up * y1, b + Vector3.up * y1, outward);
			}
			m.Quad(c + corner[0] + Vector3.up * y1, c + corner[1] + Vector3.up * y1, c + corner[3] + Vector3.up * y1, c + corner[2] + Vector3.up * y1, Vector3.up);
		}

		/// <summary>The faces of <paramref name="m"/> whose normal isn't a unit vector, or doesn't match its triangle's winding (meshcheck).</summary>
		internal static int Broken(Part m)
		{
			int bad = 0;
			for (int t = 0; t + 2 < m.T.Count; t += 3)
			{
				Vector3 a = m.V[m.T[t]], b = m.V[m.T[t + 1]], c = m.V[m.T[t + 2]], n = m.N[m.T[t]];
				float len = n.magnitude;
				// As RoadMesh winds them: (b - a) x (c - a) along the normal.
				Vector3 wind = Vector3.Cross(b - a, c - a);
				if (float.IsNaN(len) || Math.Abs(len - 1f) > 1e-3f || (wind.sqrMagnitude > 1e-12f && Vector3.Dot(wind, n) < 0f))
				{
					bad++;
				}
			}
			return bad;
		}
	}
}
