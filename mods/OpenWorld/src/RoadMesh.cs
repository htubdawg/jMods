using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>One tile's road surfaces, worked out on a worker thread: vertices relative to the tile's corner, one triangle list per material.</summary>
	internal sealed class RoadMeshData
	{
		internal Vector3[] Vertices;
		internal Vector3[] Normals;
		internal Vector2[] Uv;
		internal int[][] Triangles;
	}

	/// <summary>
	/// The drawn terrain's height (in the scene) at a world point: the 5-unit grid's triangles, split as the streamer splits them, from
	/// a tile's own height samples where it has them and <see cref="WorldGen.Height"/> beyond. For laying things exactly on the ground.
	/// </summary>
	internal sealed class TerrainGrid
	{
		internal const double Step = 5.0;
		private readonly double x0;
		private readonly double z0;
		private readonly int side;
		private readonly float[] h;

		/// <summary>Samples <paramref name="h"/> (<paramref name="side"/> a row, null for none) on the grid from world (x0, z0).</summary>
		internal TerrainGrid(double x0, double z0, int side, float[] h)
		{
			this.x0 = x0;
			this.z0 = z0;
			this.side = side;
			this.h = h;
		}

		private double Sample(double gx, double gz)
		{
			if (h != null)
			{
				int i = (int)Math.Round((gx - x0) / Step), j = (int)Math.Round((gz - z0) / Step);
				if (i >= 0 && j >= 0 && i < side && j < side)
				{
					return h[j * side + i];
				}
			}
			return (float)WorldGen.Height(gx, gz);
		}

		internal double At(double x, double z)
		{
			double gx = Math.Floor(x / Step), gz = Math.Floor(z / Step);
			double fx = x / Step - gx, fz = z / Step - gz;
			gx *= Step;
			gz *= Step;
			double a = Sample(gx, gz), b = Sample(gx + Step, gz), c = Sample(gx, gz + Step), d = Sample(gx + Step, gz + Step);
			return fx + fz <= 1.0 ? a + (b - a) * fx + (c - a) * fz : d + (c - d) * (1.0 - fx) + (b - d) * (1.0 - fz);
		}
	}

	/// <summary>
	/// The road surfaces: a ribbon per road, cut into the pieces each tile draws (<see cref="Network.PiecesIn"/>), with a pixel-art
	/// texture per class made in code to match the game's look. Bridges get concrete sides and parapets. The ribbon's corners come from
	/// <see cref="Network.Point"/>, worked out the same way in every tile, so pieces meet exactly across tile edges. Where a road ends on
	/// or crosses one drawn over it, it is cut out along the other's edges (<see cref="Network.Gap"/>), its mouth flared
	/// (<see cref="Network.HalfAt"/>). Every paved road has a gravel verge each side down to the ground (a mesh of its own: it has its own
	/// grip), or in a town or village a paved sidewalk. Farm tracks and footpaths are ribbons of their own (their own grip), with soft
	/// edges down to the ground, on a shallow bed pressed into it.
	/// </summary>
	internal static class RoadMesh
	{
		/// <summary>Length of road one texture repeat covers (and the dash pattern's period).</summary>
		internal const float TextureLength = 40f;

		/// <summary>Materials of the paved mesh: one per paved class (Trunk to Lane), then the bridges' concrete, a covered bridge's boards and its roof.</summary>
		internal const int Concrete = 5, Boards = 6, Shingles = 7;

		/// <summary>
		/// A lane's bridge this long or shorter (its whole deck, banks included) is a covered bridge (<see cref="Covered"/>); longer ones,
		/// and every bigger road's, are concrete.
		/// </summary>
		private const double CoveredLongest = 280.0;

		/// <summary>A covered bridge: its boarded walls' height, its eaves' (clear of any car), the roof's overhang and its pitch (rise over run).</summary>
		private const float CoveredBoards = 8f, CoveredEaves = 13f, CoveredOver = 1.8f, CoveredPitch = 0.6f;

		/// <summary>The verge's outer edge lies this far over the drawn ground, so it never flickers into it.</summary>
		private const double VergeLift = 0.03;

		/// <summary>Pieces within this distance of a mouth are cut finer (2 units), so the flare's curve is smooth.</summary>
		private const double Fine = 16.0;

		/// <summary>Materials of the unpaved mesh: farm tracks, footpaths, the rally stage, then drives.</summary>
		internal const int TrackMaterial = 0, PathMaterial = 1, RallyMaterial = 2, DriveMaterial = 3;

		/// <summary>The sidewalk's back stands this far over the ground before its kerb goes down under it.</summary>
		private const double KerbOut = 0.8;

		/// <summary>
		/// The tile's paved roads, and in <paramref name="verges"/> their verges, in <paramref name="sidewalks"/> the sidewalks of town and
		/// village streets, in <paramref name="tracks"/> the farm tracks and footpaths; null if it has none. <paramref name="terrain"/>
		/// gives the drawn ground's height, which each verge and soft edge comes down to. <paramref name="median"/> holds the trunk's
		/// grass median, drawn with the trunk's own material but a part of its own so it handles as the ground does, not as tarmac.
		/// </summary>
		internal static RoadMeshData Build(int tx, int tz, float tileSize, TerrainGrid terrain, out RoadMeshData verges, out RoadMeshData sidewalks, out RoadMeshData tracks, out RoadMeshData median)
		{
			verges = sidewalks = tracks = median = null;
			List<long> pieces = Network.PiecesIn(tx, tz, tileSize);
			if (pieces == null || pieces.Count == 0)
			{
				return null;
			}
			Mesher roads = new Mesher(tx * (double)tileSize, tz * (double)tileSize, Shingles + 1);
			Mesher sides = new Mesher(tx * (double)tileSize, tz * (double)tileSize, 1);
			Mesher walks = new Mesher(tx * (double)tileSize, tz * (double)tileSize, 1);
			Mesher ribbons = new Mesher(tx * (double)tileSize, tz * (double)tileSize, DriveMaterial + 1);
			Mesher grass = new Mesher(tx * (double)tileSize, tz * (double)tileSize, Shingles + 1);
			List<(double t0, double t1)> spans = new List<(double, double)>();
			List<(double apex, int side, double from, double to)> fans = new List<(double, int, double, double)>();
			foreach (long piece in pieces)
			{
				int r = (int)(piece >> 32);
				Network.Road road = Network.Roads[r];
				int i = (int)(uint)piece;
				if (Network.Unpaved(road.Kind))
				{
					Ribbon(ribbons, road, i, terrain);
					continue;
				}
				bool bridge = road.Bridge[i] && road.Bridge[i + 1];
				bool verge = !road.Bridge[i] && !road.Bridge[i + 1];
				int cuts = NearCut(road, i) ? 4 : 1;
				Network.Spans(road, i, spans);
				foreach ((double t0, double t1) in spans)
				{
					for (int c = 0; c < cuts; c++)
					{
						double a = t0 + (t1 - t0) * c / cuts, b = c == cuts - 1 ? t1 : t0 + (t1 - t0) * (c + 1) / cuts;
						Strip(roads, grass, road, i, a, b, bridge);
					}
				}
				if (road.Kind == RoadKind.Trunk)
				{
					TrunkPaint(roads, r, road, i, spans);
					KRail(roads, r, road, i, spans);
				}
				if (road.Wide > 0.0)
				{
					BayPaint(roads, road, i, spans);
				}
				if (verge)
				{
					// Each side's verge or sidewalk along its own edge, which runs on past the full width to its own cut.
					for (int side = -1; side <= 1; side += 2)
					{
						bool walk = Sidewalk(road, i, side);
						Network.EdgeSpans(road, i, side, spans);
						foreach ((double t0, double t1) in spans)
						{
							for (int c = 0; c < cuts; c++)
							{
								double a = t0 + (t1 - t0) * c / cuts, b = c == cuts - 1 ? t1 : t0 + (t1 - t0) * (c + 1) / cuts;
								Beside(walk ? walks : sides, walk, road, r, i, a, b, side, terrain);
							}
						}
					}
				}
				Network.Fans(road, i, fans);
				foreach ((double apex, int side, double from, double to) in fans)
				{
					Fan(roads, road, apex, side, from, to);
				}
				if ((i == 0 && road.Dead0) || (i == road.Count - 2 && road.Dead1))
				{
					Cap(roads, sides, walks, road, i == 0 ? 0 : 1, terrain);
				}
			}
			foreach (Network.Hub hub in Network.Hubs)
			{
				if (hub.Tris != null && Math.Floor(hub.X / tileSize) == tx && Math.Floor(hub.Z / tileSize) == tz)
				{
					Plate(roads, sides, walks, hub, terrain);
				}
			}
			verges = sides.Done();
			sidewalks = walks.Done();
			tracks = ribbons.Done();
			median = grass.Done();
			return roads.Done();
		}

		/// <summary>Steps round a dead end's rounded end (each 15 degrees).</summary>
		private const int CapSteps = 12;

		/// <summary>
		/// A paved road's dead end at its start (0) or end (1): the paving rounded off in a half disc as wide as the road, level with
		/// its end, and round it the verge (or, where both sides have one, the sidewalk) carried on from the sides down to the ground,
		/// so the road gives way to the ground all round instead of ending in a square edge.
		/// </summary>
		private static void Cap(Mesher paved, Mesher verges, Mesher walks, Network.Road road, int end, TerrainGrid terrain)
		{
			int n = road.Count, k = end == 0 ? 0 : n - 1, i = end == 0 ? 0 : n - 2;
			double t = end == 0 ? 0.0 : 1.0, s = road.S[k];
			Network.Side(road, k, out double sx, out double sz);
			// Outward from the end: the road's forward way at its end, back along it at its start.
			double fx = sz, fz = -sx;
			if (end == 0)
			{
				fx = -fx;
				fz = -fz;
			}
			double half = Network.HalfAt(road, s);
			Network.Point(road, i, t, 0, 0.0, out double cx, out double cz, out double cy);
			Network.Point(road, i, t, 1, 0.0, out double _, out double _, out double ly);
			// The surface's cross-fall at the end, carried round the half disc.
			double tilt = (ly - cy) / Math.Max(1e-6, half);
			bool walk = Sidewalk(road, i, 1) && Sidewalk(road, i, -1);
			Mesher ring = walk ? walks : verges;
			Vector3 centre = new Vector3((float)(cx - paved.Ox), (float)(cy + Network.Lift), (float)(cz - paved.Oz));
			float vc = (float)(s / TextureLength);
			Vector3 prevRim = default, prevMid = default, prevOut = default;
			float prevU = 0f, prevV = 0f;
			for (int step = 0; step <= CapSteps; step++)
			{
				// From the left edge round the end to the right edge.
				double a = DetMath.Pi * step / CapSteps;
				double across = DetMath.Cos(a), ahead = DetMath.Sin(a);
				double dx = sx * across + fx * ahead, dz = sz * across + fz * ahead;
				double rimY = cy + tilt * half * across;
				Vector3 rim = new Vector3((float)(cx + dx * half - paved.Ox), (float)(rimY + Network.Lift), (float)(cz + dz * half - paved.Oz));
				float u = (float)(0.5 - 0.5 * across), v = (float)((s + (end == 0 ? -1.0 : 1.0) * half * ahead) / TextureLength);
				double wx = cx + dx * (half + Network.Verge), wz = cz + dz * (half + Network.Verge);
				double mx = cx + dx * (half + Network.Verge * 0.5), mz = cz + dz * (half + Network.Verge * 0.5);
				Vector3 mid, outer;
				if (walk)
				{
					// Flat to its back, then the kerb down under the ground (as PavementSection).
					double back = Math.Max(rimY + Network.Lift - 0.02, terrain.At(wx, wz) + VergeLift);
					double fx2 = cx + dx * (half + Network.Verge + KerbOut), fz2 = cz + dz * (half + Network.Verge + KerbOut);
					mid = new Vector3((float)(wx - paved.Ox), (float)back, (float)(wz - paved.Oz));
					outer = new Vector3((float)(fx2 - paved.Ox), (float)Math.Min(back, terrain.At(fx2, fz2) - 0.25), (float)(fz2 - paved.Oz));
				}
				else
				{
					double outerY = terrain.At(wx, wz) + VergeLift;
					double middleY = Math.Max((rimY + Network.Lift + outerY) * 0.5, terrain.At(mx, mz) + VergeLift);
					mid = new Vector3((float)(mx - paved.Ox), (float)middleY, (float)(mz - paved.Oz));
					outer = new Vector3((float)(wx - paved.Ox), (float)outerY, (float)(wz - paved.Oz));
				}
				if (step > 0)
				{
					paved.Triangle(Paving(road.Kind), centre, prevRim, rim, new Vector2(0.5f, vc), new Vector2(prevU, prevV), new Vector2(u, v));
					float va = prevV * TextureLength / 4f, vb = v * TextureLength / 4f;
					if (walk)
					{
						ring.Quad(0, prevRim, rim, prevMid, mid, new Vector2(0f, va), new Vector2(0f, vb), new Vector2(1f, va), new Vector2(1f, vb));
						ring.Quad(0, prevMid, mid, prevOut, outer, new Vector2(0.9f, va), new Vector2(0.9f, vb), new Vector2(1f, va), new Vector2(1f, vb));
					}
					else
					{
						ring.Quad(0, prevRim, rim, prevMid, mid, new Vector2(0f, prevV), new Vector2(0f, v), new Vector2(0.5f, prevV), new Vector2(0.5f, v));
						ring.Quad(0, prevMid, mid, prevOut, outer, new Vector2(0.5f, prevV), new Vector2(0.5f, v), new Vector2(1f, prevV), new Vector2(1f, v));
					}
				}
				prevRim = rim;
				prevMid = mid;
				prevOut = outer;
				prevU = u;
				prevV = v;
			}
		}

		/// <summary>
		/// A hub's plate (<see cref="Network.Hub"/>), drawn by the tile its place is in: plain asphalt of its biggest arm's class (no
		/// markings: the arms' lines stop at their cuts, as at a real junction), and round it, except across the arms' cuts, the verge
		/// or (where both arms of a corner have one) the sidewalk, carried on from the arms' own.
		/// </summary>
		private static void Plate(Mesher paved, Mesher verges, Mesher walks, Network.Hub hub, TerrainGrid terrain)
		{
			int m = hub.PX.Length, arms = hub.Arm.Length;
			int material = Paving(hub.Kind);
			// Columns of the class's texture clear of its lines, stretched across the plate.
			float lo, hi;
			switch (hub.Kind)
			{
				case RoadKind.Trunk: lo = (12.5f + TrunkLanes.Shift) / TrunkLanes.Width; hi = (21.5f + TrunkLanes.Shift) / TrunkLanes.Width; break;
				case RoadKind.Primary: lo = 3.5f / 28f; hi = 12.5f / 28f; break;
				case RoadKind.Secondary: lo = 2.5f / 24f; hi = 10.5f / 24f; break;
				case RoadKind.Street: lo = 0.5f / 20f; hi = 8.5f / 20f; break;
				default: lo = 1.5f / 15f; hi = 12.5f / 15f; break;
			}
			double spanX = Math.Max(1e-6, hub.MaxX - hub.MinX);
			Vector3[] p = new Vector3[m];
			Vector2[] uv = new Vector2[m];
			for (int k = 0; k < m; k++)
			{
				p[k] = new Vector3((float)(hub.PX[k] - paved.Ox), (float)(hub.PY[k] + Network.Lift), (float)(hub.PZ[k] - paved.Oz));
				uv[k] = new Vector2(lo + (hi - lo) * (float)((hub.PX[k] - hub.MinX) / spanX), (float)(hub.PZ[k] / TextureLength));
			}
			int[] t = hub.Tris;
			for (int k = 0; k + 2 < t.Length; k += 3)
			{
				paved.Triangle(material, p[t[k]], p[t[k + 1]], p[t[k + 2]], uv[t[k]], uv[t[k + 1]], uv[t[k + 2]]);
			}
			// Each corner's sidewalk, if both its arms have one there.
			bool[] walk = new bool[arms];
			for (int i = 0; i < arms; i++)
			{
				Network.HubArmPiece(hub, i, 1, out Network.Road ra, out int pa, out int sa);
				Network.HubArmPiece(hub, (i + 1) % arms, -1, out Network.Road rb, out int pb, out int sb);
				walk[i] = Sidewalk(ra, pa, sa) && Sidewalk(rb, pb, sb);
			}
			// The way out at each point: across the arm on an arm's edge; else between its outline edges' outward sides.
			double[] ox = new double[m], oz = new double[m];
			for (int k = 0; k < m; k++)
			{
				if (Network.HubOut(hub, k, 1.0, out double ax, out double az))
				{
					ox[k] = ax - hub.PX[k];
					oz[k] = az - hub.PZ[k];
					continue;
				}
				int a = (k + m - 1) % m, b = (k + 1) % m;
				double nx = (hub.PZ[k] - hub.PZ[a]) + (hub.PZ[b] - hub.PZ[k]), nz = -(hub.PX[k] - hub.PX[a]) - (hub.PX[b] - hub.PX[k]);
				double l = Math.Sqrt(nx * nx + nz * nz);
				ox[k] = nx / Math.Max(1e-9, l);
				oz[k] = nz / Math.Max(1e-9, l);
			}
			double along = 0.0;
			for (int k = 0; k < m; k++)
			{
				int q = (k + 1) % m;
				double len = Math.Sqrt((hub.PX[q] - hub.PX[k]) * (hub.PX[q] - hub.PX[k]) + (hub.PZ[q] - hub.PZ[k]) * (hub.PZ[q] - hub.PZ[k]));
				if (hub.Corner[k] < 0)
				{
					along += len;
					continue;
				}
				bool w = walk[hub.Corner[k]];
				// Left out where it would lie on another road's paving (one meeting an arm within the plate's reach), in bits of
				// Trim there, as a road's verge is (see Beside).
				int bits = KerbClear(hub, k, q, ox, oz, 0.0) && KerbClear(hub, k, q, ox, oz, 0.5) && KerbClear(hub, k, q, ox, oz, 1.0) ? 1 : Math.Max(1, (int)Math.Ceiling(len / Trim));
				bool was = bits == 1 || KerbClear(hub, k, q, ox, oz, 0.0);
				for (int b = 0; b < bits; b++)
				{
					double f0 = b / (double)bits, f1 = (b + 1) / (double)bits;
					bool now = bits == 1 || KerbClear(hub, k, q, ox, oz, f1);
					if (was && now)
					{
						KerbBit(paved, verges, walks, hub, p, ox, oz, k, q, f0, f1, along, len, w, terrain);
					}
					was = now;
				}
				along += len;
			}
		}

		/// <summary>Whether the plate's verge or sidewalk, at fraction f of outline edge k to q, is off every road's paving (its middle and outer edge).</summary>
		private static bool KerbClear(Network.Hub hub, int k, int q, double[] ox, double[] oz, double f)
		{
			double x = hub.PX[k] + (hub.PX[q] - hub.PX[k]) * f, z = hub.PZ[k] + (hub.PZ[q] - hub.PZ[k]) * f;
			double nx = ox[k] + (ox[q] - ox[k]) * f, nz = oz[k] + (oz[q] - oz[k]) * f;
			double nl = Math.Sqrt(nx * nx + nz * nz);
			nx /= Math.Max(1e-9, nl);
			nz /= Math.Max(1e-9, nl);
			return !Network.OnOtherPaving(x + nx * Network.Verge, z + nz * Network.Verge, -1) && !Network.OnOtherPaving(x + nx * Network.Verge * 0.5, z + nz * Network.Verge * 0.5, -1);
		}

		/// <summary>The plate's verge or sidewalk over fractions f0 to f1 of outline edge k to q (<paramref name="along"/> the outline to k, <paramref name="len"/> the edge's length).</summary>
		private static void KerbBit(Mesher paved, Mesher verges, Mesher walks, Network.Hub hub, Vector3[] p, double[] ox, double[] oz, int k, int q, double f0, double f1, double along, double len, bool walk, TerrainGrid terrain)
		{
			Vector3[] inner = new Vector3[2], middle = new Vector3[2], outer = new Vector3[2];
			float[] v = new float[2];
			for (int e = 0; e < 2; e++)
			{
				double f = e == 0 ? f0 : f1;
				double x = hub.PX[k] + (hub.PX[q] - hub.PX[k]) * f, z = hub.PZ[k] + (hub.PZ[q] - hub.PZ[k]) * f;
				double nx = ox[k] + (ox[q] - ox[k]) * f, nz = oz[k] + (oz[q] - oz[k]) * f;
				double nl = Math.Sqrt(nx * nx + nz * nz);
				inner[e] = Vector3.Lerp(p[k], p[q], (float)f);
				KerbSection(inner[e], x, z, nx / Math.Max(1e-9, nl), nz / Math.Max(1e-9, nl), walk, terrain, paved, out middle[e], out outer[e]);
				v[e] = (float)((along + len * f) / (walk ? 4.0 : TextureLength));
			}
			if (walk)
			{
				walks.Quad(0, inner[0], inner[1], middle[0], middle[1], new Vector2(0f, v[0]), new Vector2(0f, v[1]), new Vector2(1f, v[0]), new Vector2(1f, v[1]));
				walks.Quad(0, middle[0], middle[1], outer[0], outer[1], new Vector2(0.9f, v[0]), new Vector2(0.9f, v[1]), new Vector2(1f, v[0]), new Vector2(1f, v[1]));
			}
			else
			{
				verges.Quad(0, inner[0], inner[1], middle[0], middle[1], new Vector2(0f, v[0]), new Vector2(0f, v[1]), new Vector2(0.5f, v[0]), new Vector2(0.5f, v[1]));
				verges.Quad(0, middle[0], middle[1], outer[0], outer[1], new Vector2(0.5f, v[0]), new Vector2(0.5f, v[1]), new Vector2(1f, v[0]), new Vector2(1f, v[1]));
			}
		}

		/// <summary>
		/// A plate's verge or sidewalk section out from an outline point (inner, in the mesher's frame; world x, z; the unit way out):
		/// as <see cref="Section"/> (middle, outer) or <see cref="PavementSection"/> (back, kerb's foot) do for a road's edge.
		/// </summary>
		private static void KerbSection(Vector3 inner, double x, double z, double ox, double oz, bool walk, TerrainGrid terrain, Mesher m, out Vector3 middle, out Vector3 outer)
		{
			if (walk)
			{
				double wx = x + ox * Network.Verge, wz = z + oz * Network.Verge;
				double fx = x + ox * (Network.Verge + KerbOut), fz = z + oz * (Network.Verge + KerbOut);
				double y = Math.Max(inner.y - 0.02, terrain.At(wx, wz) + VergeLift);
				middle = new Vector3((float)(wx - m.Ox), (float)y, (float)(wz - m.Oz));
				outer = new Vector3((float)(fx - m.Ox), (float)Math.Min(y, terrain.At(fx, fz) - 0.25), (float)(fz - m.Oz));
				return;
			}
			double mx = x + ox * Network.Verge * 0.5, mz = z + oz * Network.Verge * 0.5;
			double ex = x + ox * Network.Verge, ez = z + oz * Network.Verge;
			double outerY = terrain.At(ex, ez) + VergeLift;
			double middleY = Math.Max((inner.y + outerY) * 0.5, terrain.At(mx, mz) + VergeLift);
			middle = new Vector3((float)(mx - m.Ox), (float)middleY, (float)(mz - m.Oz));
			outer = new Vector3((float)(ex - m.Ox), (float)outerY, (float)(ez - m.Oz));
		}

		/// <summary>Length of the bits a verge or sidewalk is cut into where it reaches another road, so it stops at that road's edge.</summary>
		private const double Trim = 0.5;

		/// <summary>
		/// The verge or sidewalk on one side over fractions a to b of piece i, left out where it would lie on another road's paving
		/// (the mouth of a road meeting this one): where that is near, in bits of <see cref="Trim"/>, so it stops at the mouth's edge.
		/// (Whole pieces were left out, so up to a piece of ground showed beside every mouth.)
		/// </summary>
		private static void Beside(Mesher m, bool walk, Network.Road road, int r, int i, double a, double b, int side, TerrainGrid terrain)
		{
			if (!Clear(road, r, i, a, side) || !Clear(road, r, i, (a + b) * 0.5, side) || !Clear(road, r, i, b, side))
			{
				double len = (road.S[i + 1] - road.S[i]) * (b - a);
				int bits = Math.Max(1, (int)Math.Ceiling(len / Trim));
				bool was = Clear(road, r, i, a, side);
				for (int k = 0; k < bits; k++)
				{
					double p = a + (b - a) * k / bits, q = k == bits - 1 ? b : a + (b - a) * (k + 1) / bits;
					bool now = Clear(road, r, i, q, side);
					if (was && now)
					{
						Side(m, walk, road, i, p, q, side, terrain);
					}
					was = now;
				}
				return;
			}
			Side(m, walk, road, i, a, b, side, terrain);
		}

		/// <summary>Whether the verge's or sidewalk's outer edge and middle at fraction t of piece i are off every other road's paving.</summary>
		private static bool Clear(Network.Road road, int r, int i, double t, int side)
		{
			Network.Point(road, i, t, side, Network.Verge, out double x, out double z, out double _);
			Network.Point(road, i, t, side, Network.Verge * 0.5, out double mx, out double mz, out double _);
			return !Network.OnOtherPaving(x, z, r) && !Network.OnOtherPaving(mx, mz, r);
		}

		private static void Side(Mesher m, bool walk, Network.Road road, int i, double a, double b, int side, TerrainGrid terrain)
		{
			if (walk)
			{
				Pavement(m, road, i, a, b, side, terrain);
			}
			else
			{
				Verge(m, road, i, a, b, side, terrain);
			}
		}

		/// <summary>
		/// Whether piece i of a paved road has a sidewalk on <paramref name="side"/> rather than a gravel verge: a street or main road in a
		/// town or village, except in front of a lot (a car park or forecourt is driven onto from the road, so the verge stays there).
		/// Shared with tools/meshcheck.
		/// </summary>
		internal static bool Sidewalk(Network.Road road, int i, int side)
		{
			if (road.Kind != RoadKind.Street && road.Kind != RoadKind.Primary && road.Kind != RoadKind.Secondary)
			{
				return false;
			}
			Network.Point(road, i, 0.5, side, Network.Verge * 0.5, out double x, out double z, out double _);
			Places.Place place = Places.At(x, z);
			return place != null && place.Kind != PlaceKind.Hamlet && !Town.Taken(x, z, 4.0);
		}

		/// <summary>
		/// A track's or path's ribbon over piece i: its middle on its pressed bed, a soft edge each side down to the drawn ground (which
		/// is the bed there, flat well past it). Its texture runs across the whole width, edges included.
		/// </summary>
		private static void Ribbon(Mesher m, Network.Road road, int i, TerrainGrid terrain)
		{
			int material = road.Kind == RoadKind.Path ? PathMaterial : road.Kind == RoadKind.Rally ? RallyMaterial : road.Kind == RoadKind.Drive ? DriveMaterial : TrackMaterial;
			double edge = Network.EdgeOf(road.Kind);
			float across = (float)(road.Half + edge), inner = (float)(edge / (2.0 * across));
			float va = V(road, i, 0.0), vb = V(road, i, 1.0);
			Vector3 la = m.At(road, i, 0.0, 1, 0.0), lb = m.At(road, i, 1.0, 1, 0.0);
			Vector3 ra = m.At(road, i, 0.0, -1, 0.0), rb = m.At(road, i, 1.0, -1, 0.0);
			m.Quad(material, la, lb, ra, rb, new Vector2(inner, va), new Vector2(inner, vb), new Vector2(1f - inner, va), new Vector2(1f - inner, vb));
			// At a dead end the soft edges narrow with the ribbon (Network.Fade).
			double ea = edge * Network.Fade(road, road.S[i]), eb = edge * Network.Fade(road, road.S[i + 1]);
			for (int side = -1; side <= 1; side += 2)
			{
				Vector3 ia = side > 0 ? la : ra, ib = side > 0 ? lb : rb;
				Vector3 oa = Ground(m, road, i, 0.0, side, ea, terrain), ob = Ground(m, road, i, 1.0, side, eb, terrain);
				float u = side > 0 ? 0f : 1f;
				m.Quad(material, ia, ib, oa, ob, new Vector2(side > 0 ? inner : 1f - inner, va), new Vector2(side > 0 ? inner : 1f - inner, vb), new Vector2(u, va), new Vector2(u, vb));
			}
		}

		/// <summary>The point <paramref name="beyond"/> past a road's edge at fraction t of piece i, just over the drawn ground.</summary>
		private static Vector3 Ground(Mesher m, Network.Road road, int i, double t, int side, double beyond, TerrainGrid terrain)
		{
			Network.Point(road, i, t, side, beyond, out double x, out double z, out double _);
			return new Vector3((float)(x - m.Ox), (float)(terrain.At(x, z) + VergeLift), (float)(z - m.Oz));
		}

		/// <summary>
		/// A sidewalk on one side over fractions a to b of piece i: flat from the road's edge, at its surface's height, to
		/// <see cref="Network.Verge"/> beyond it, then a kerb down under the ground (where the ground there is higher, it lies on it).
		/// </summary>
		private static void Pavement(Mesher m, Network.Road road, int i, double a, double b, int side, TerrainGrid terrain)
		{
			PavementSection(m, road, i, a, side, terrain, out Vector3 ia, out Vector3 oa, out Vector3 ka, out double _, out double _);
			PavementSection(m, road, i, b, side, terrain, out Vector3 ib, out Vector3 ob, out Vector3 kb, out double _, out double _);
			float va = (float)((road.S[i] * (1.0 - a) + road.S[i + 1] * a) / 4.0), vb = (float)((road.S[i] * (1.0 - b) + road.S[i + 1] * b) / 4.0);
			m.Quad(0, ia, ib, oa, ob, new Vector2(0f, va), new Vector2(0f, vb), new Vector2(1f, va), new Vector2(1f, vb));
			m.Quad(0, oa, ob, ka, kb, new Vector2(0.9f, va), new Vector2(0.9f, vb), new Vector2(1f, va), new Vector2(1f, vb));
		}

		/// <summary>
		/// A sidewalk's cross-section at fraction t of piece i: its inner edge (the road's edge), its back edge and the foot of its kerb,
		/// relative to the mesher's corner, and the back edge's world position. Shared with tools/meshcheck.
		/// </summary>
		internal static void PavementSection(Mesher m, Network.Road road, int i, double t, int side, TerrainGrid terrain, out Vector3 inner, out Vector3 back, out Vector3 foot, out double wx, out double wz)
		{
			inner = m.At(road, i, t, side, 0.0);
			Network.Point(road, i, t, side, Network.Verge, out wx, out wz, out double _);
			Network.Point(road, i, t, side, Network.Verge + KerbOut, out double fx, out double fz, out double _);
			double ground = terrain.At(wx, wz);
			double y = Math.Max(inner.y - 0.02, ground + VergeLift);
			back = new Vector3((float)(wx - m.Ox), (float)y, (float)(wz - m.Oz));
			foot = new Vector3((float)(fx - m.Ox), (float)Math.Min(y, terrain.At(fx, fz) - 0.25), (float)(fz - m.Oz));
		}

		/// <summary>Whether piece i is within <see cref="Fine"/> of a cut, where the mouth flares.</summary>
		private static bool NearCut(Network.Road road, int i)
		{
			foreach (Network.Gap g in road.Gaps)
			{
				if (road.S[i] < g.C1 + Fine && road.S[i + 1] > g.C0 - Fine)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Columns of the trunk's texture the junction paint samples: the solid white edge line, the yellow line by the median.</summary>
		private const float TrunkSolid = (3.5f + TrunkLanes.Shift) / TrunkLanes.Width, TrunkYellow = (26.5f + TrunkLanes.Shift) / TrunkLanes.Width;
		/// <summary>The paint stands this far over the surface, so it is drawn over it.</summary>
		private const float PaintLift = 0.03f;
		/// <summary>How far out from the centre line the asphalt laid over the median reaches: over the yellow line by the median, to the inner lane.</summary>
		private const double MedianPave = TrunkLanes.MedianHalf + TrunkLanes.InnerShoulder + 0.6;

		/// <summary>
		/// The trunk's junction paint (<see cref="TrunkLanes"/>) over piece i where it is drawn: at each junction, the grass median paved
		/// over for the opening and the white edge line broken across the side road's mouth (a line drivers may cross there); each
		/// left-turn bay paved into the median on its carriageway's side, opening out over its taper at the far end, with the white line
		/// between it and the inner lane dotted over the taper and the bay's first stretch (where cars move into it) and solid up to the
		/// junction, and the yellow line along its median side. Drawn with the trunk's own material, from its columns; the asphalt tiled
		/// at the texture's own scale (<see cref="Pave"/>).
		/// </summary>
		private static void TrunkPaint(Mesher m, int r, Network.Road road, int i, List<(double t0, double t1)> spans)
		{
			double sa = road.S[i], sb = road.S[i + 1];
			if (sb <= sa)
			{
				return;
			}
			foreach (TrunkLanes.Junction j in TrunkLanes.Junctions)
			{
				double mouth = Network.Roads[j.Other].Half + EdgeGapFlare;
				double reach = Math.Max(TrunkLanes.Mouth, mouth);
				if (j.Road != r || j.S + reach <= sa || j.S - reach >= sb)
				{
					continue;
				}
				foreach ((double t0, double t1) in spans)
				{
					double a = Math.Max(t0, (j.S - TrunkLanes.Mouth - sa) / (sb - sa)), b = Math.Min(t1, (j.S + TrunkLanes.Mouth - sa) / (sb - sa));
					if (b > a)
					{
						Pave(m, road, i, a, b, -MedianPave, MedianPave, -MedianPave, MedianPave, PaintLift);
					}
					// The edge line broken across the side road's mouth (both sides at a crossroads).
					a = Math.Max(t0, (j.S - mouth - sa) / (sb - sa));
					b = Math.Min(t1, (j.S + mouth - sa) / (sb - sa));
					if (b > a)
					{
						for (int side = -1; side <= 1; side += 2)
						{
							if (j.Side == 0 || j.Side == side)
							{
								Pave(m, road, i, a, b, side * (EdgeOff - 0.9), side * (EdgeOff + 0.9), side * (EdgeOff - 0.9), side * (EdgeOff + 0.9), PaintLift);
							}
						}
					}
				}
			}
			double w = TrunkLanes.MedianHalf + TrunkLanes.InnerShoulder;
			foreach (TrunkLanes.Zone z in TrunkLanes.Zones)
			{
				if (z.Road != r || z.S1 <= sa || z.S0 >= sb)
				{
					continue;
				}
				// The carriageway going the way S grows is on the right (offsets negative), its bay between it and the centre line.
				double side = z.Dir > 0 ? -1.0 : 1.0;
				// Where the dotted line gives way to the solid one: past the taper and a little more, from the bay's far end.
				double dotted = TrunkLanes.Taper + EntryDotted;
				double solid0 = z.Dir > 0 ? z.S0 + dotted : z.S0, solid1 = z.Dir > 0 ? z.S1 : z.S1 - dotted;
				foreach ((double t0, double t1) in spans)
				{
					double a = Math.Max(t0, (z.S0 - sa) / (sb - sa)), b = Math.Min(t1, (z.S1 - sa) / (sb - sa));
					if (b <= a)
					{
						continue;
					}
					// Short steps, so the taper comes out as a slant.
					int steps = Math.Max(1, (int)Math.Ceiling((b - a) * (sb - sa) / 20.0));
					for (int k = 0; k < steps; k++)
					{
						double ta = a + (b - a) * k / steps, tb = a + (b - a) * (k + 1) / steps;
						double ea = BayEdge(z, sa + (sb - sa) * ta), eb = BayEdge(z, sa + (sb - sa) * tb);
						Pave(m, road, i, ta, tb, side * ea, side * MedianPave, side * eb, side * MedianPave, PaintLift);
						// The lines over the bay's asphalt, a little higher so they never fight with it.
						Paint(m, road, i, ta, tb, side * (ea - 0.5), side * (ea + 0.5), side * (eb - 0.5), side * (eb + 0.5), TrunkYellow, PaintLift * 2f);
					}
					// The white line: solid by the junction, dotted where cars move in (dashes counted from the bay's far end, so every bay's
					// are alike).
					WhiteLine(m, road, i, a, b, Math.Max(z.S0, solid0), Math.Min(z.S1, solid1), side * w);
					for (double d = 0.0; d + DotOn <= dotted; d += DotOn + DotOff)
					{
						double d0 = z.Dir > 0 ? z.S0 + d : z.S1 - d - DotOn;
						WhiteLine(m, road, i, a, b, d0, d0 + DotOn, side * w);
					}
				}
			}
		}

		/// <summary>The trunk's white edge line, from the centre line (its texture column's middle).</summary>
		private const double EdgeOff = TrunkLanes.Half - TrunkLanes.Shift - 3.5;
		/// <summary>The edge line is broken this far past the side road's paving each way (its flared mouth).</summary>
		private const double EdgeGapFlare = 8.0;
		/// <summary>A bay's white line is dotted for this far past its taper (the rest solid to the junction).</summary>
		private const double EntryDotted = 60.0;
		/// <summary>The dotted line's dashes and gaps along the road (MUTCD's dotted lane line, 3 ft on and 9 ft off, at the game's scale).</summary>
		private const double DotOn = 3.0, DotOff = 9.0;
		/// <summary>The plain asphalt columns of the trunk's texture (between the edge line and the lane line), one unit each.</summary>
		private const double AsphaltCol0 = 4.0 + TrunkLanes.Shift, AsphaltCols = 9.5;

		/// <summary>The white line a unit wide at offset <paramref name="off"/>, from <paramref name="s0"/> to <paramref name="s1"/> along the road, clipped to fractions a to b of piece i.</summary>
		private static void WhiteLine(Mesher m, Network.Road road, int i, double a, double b, double s0, double s1, double off)
		{
			double sa = road.S[i], sb = road.S[i + 1];
			double ta = Math.Max(a, (s0 - sa) / (sb - sa)), tb = Math.Min(b, (s1 - sa) / (sb - sa));
			if (tb - ta <= 1e-6)
			{
				return;
			}
			int steps = Math.Max(1, (int)Math.Ceiling((tb - ta) * (sb - sa) / 20.0));
			for (int k = 0; k < steps; k++)
			{
				double ua = ta + (tb - ta) * k / steps, ub = ta + (tb - ta) * (k + 1) / steps;
				Paint(m, road, i, ua, ub, off - 0.5, off + 0.5, off - 0.5, off + 0.5, TrunkSolid, PaintLift * 2f);
			}
		}

		/// <summary>
		/// Plain asphalt over fractions ta to tb of piece i between offsets from the centre at each end, at the texture's own scale (a
		/// texel a unit each way): cut across into strips under <see cref="AsphaltCols"/> wide, each sampling the texture's plain asphalt
		/// columns from its own left edge. One column stretched across it (as it was) drew the grain as stripes across the road.
		/// </summary>
		private static void Pave(Mesher m, Network.Road road, int i, double ta, double tb, double loA, double hiA, double loB, double hiB, float lift)
		{
			if (hiA < loA)
			{
				(loA, hiA) = (hiA, loA);
			}
			if (hiB < loB)
			{
				(loB, hiB) = (hiB, loB);
			}
			double wa = hiA - loA, wb = hiB - loB;
			if (wa < 0.05 && wb < 0.05)
			{
				return;
			}
			int n = Math.Max(1, (int)Math.Ceiling(Math.Max(wa, wb) / AsphaltCols));
			float va = V(road, i, ta), vb = V(road, i, tb);
			for (int k = 0; k < n; k++)
			{
				double a0 = loA + wa * k / n, a1 = loA + wa * (k + 1) / n, b0 = loB + wb * k / n, b1 = loB + wb * (k + 1) / n;
				Vector3 la = PaintAt(m, road, i, ta, a1, lift), lb = PaintAt(m, road, i, tb, b1, lift);
				Vector3 ra = PaintAt(m, road, i, ta, a0, lift), rb = PaintAt(m, road, i, tb, b0, lift);
				float u0 = (float)(AsphaltCol0 / TrunkLanes.Width);
				m.Quad(Paving(RoadKind.Trunk), la, lb, ra, rb, new Vector2(u0 + (float)((a1 - a0) / TrunkLanes.Width), va), new Vector2(u0 + (float)((b1 - b0) / TrunkLanes.Width), vb), new Vector2(u0, va), new Vector2(u0, vb));
			}
		}

		/// <summary>
		/// How far out from the centre line bay <paramref name="z"/>'s median-side edge is at <paramref name="s"/>: at the bay's full width
		/// (<see cref="TrunkLanes.BayOut"/>) but over the taper at its far end (away from the junction), where it closes to the inner lane.
		/// </summary>
		private static double BayEdge(TrunkLanes.Zone z, double s)
		{
			double far = z.Dir > 0 ? s - z.S0 : z.S1 - s;
			double f = Math.Max(0.0, Math.Min(1.0, far / TrunkLanes.Taper));
			double inner = TrunkLanes.MedianHalf + TrunkLanes.InnerShoulder;
			return inner + (TrunkLanes.BayOut - inner) * f;
		}

		/// <summary>A K-rail's (Jersey barrier's) half width at its foot, at its break in slope and at its top, and those heights: 32 in tall, 2 ft at the foot (about 0.8 m by 0.6 m).</summary>
		private const double RailFoot = 1.0, RailBreak = 0.75, RailTop = 0.3, RailBreakY = 0.9, RailTopY = 2.7;

		/// <summary>
		/// How far from the centre line each K-rail's middle stands: on the median's grass at its edge, its traffic face just short of the
		/// inner shoulder, as a permanent median barrier lines its carriageway (the owner, 2026-12-01: not down the middle of the median).
		/// </summary>
		internal const double KRailMid = TrunkLanes.MedianHalf - RailFoot - 0.3;

		/// <summary>
		/// The trunk's K-rails (<see cref="TrunkLanes.Rails"/>) over piece i where it is drawn: one along each carriageway's median edge
		/// (<see cref="KRailMid"/>), concrete, Jersey profile, solid (in the road mesh, so in its collider), its ends closed off.
		/// </summary>
		private static void KRail(Mesher m, int r, Network.Road road, int i, List<(double t0, double t1)> spans)
		{
			double sa = road.S[i], sb = road.S[i + 1];
			if (sb <= sa)
			{
				return;
			}
			foreach (TrunkLanes.Rail rail in TrunkLanes.Rails)
			{
				if (rail.Road != r || rail.S1 <= sa || rail.S0 >= sb)
				{
					continue;
				}
				foreach ((double t0, double t1) in spans)
				{
					double a = Math.Max(t0, (rail.S0 - sa) / (sb - sa)), b = Math.Min(t1, (rail.S1 - sa) / (sb - sa));
					if (b <= a)
					{
						continue;
					}
					if ((b - a) * (sb - sa) < 0.05)
					{
						continue;
					}
					for (int run = -1; run <= 1; run += 2)
					{
						KRailRun(m, road, i, a, b, run * KRailMid, sa, sb, rail);
					}
				}
			}
		}

		/// <summary>One K-rail over fractions a to b of piece i, its middle <paramref name="c"/> left of the centre line.</summary>
		private static void KRailRun(Mesher m, Network.Road road, int i, double a, double b, double c, double sa, double sb, TrunkLanes.Rail rail)
		{
			int steps = Math.Max(1, (int)Math.Ceiling((b - a) * (sb - sa) / 20.0));
			for (int k = 0; k < steps; k++)
			{
				double ta = a + (b - a) * k / steps, tb = a + (b - a) * (k + 1) / steps;
				// Outward: across the road at this step (from the rail's middle to each foot), and up for the top.
				Vector3 across = RailPoint(m, road, i, ta, c + 1.0, 0.0) - RailPoint(m, road, i, ta, c - 1.0, 0.0);
				for (int side = -1; side <= 1; side += 2)
				{
					Vector3 outward = across * side;
					m.Face(Concrete, RailPoint(m, road, i, ta, c + side * RailFoot, 0.0), RailPoint(m, road, i, tb, c + side * RailFoot, 0.0), RailPoint(m, road, i, ta, c + side * RailBreak, RailBreakY), RailPoint(m, road, i, tb, c + side * RailBreak, RailBreakY), outward);
					m.Face(Concrete, RailPoint(m, road, i, ta, c + side * RailBreak, RailBreakY), RailPoint(m, road, i, tb, c + side * RailBreak, RailBreakY), RailPoint(m, road, i, ta, c + side * RailTop, RailTopY), RailPoint(m, road, i, tb, c + side * RailTop, RailTopY), outward);
				}
				m.Face(Concrete, RailPoint(m, road, i, ta, c - RailTop, RailTopY), RailPoint(m, road, i, tb, c - RailTop, RailTopY), RailPoint(m, road, i, ta, c + RailTop, RailTopY), RailPoint(m, road, i, tb, c + RailTop, RailTopY), Vector3.up);
			}
			// The ends closed off where the rail starts or stops on this piece, facing away along the road.
			Vector3 along = RailPoint(m, road, i, b, c, 0.0) - RailPoint(m, road, i, a, c, 0.0);
			foreach (double t in new[] { a, b })
			{
				double st = sa + (sb - sa) * t;
				if (Math.Abs(st - rail.S0) < 0.01 || Math.Abs(st - rail.S1) < 0.01)
				{
					m.Face(Concrete, RailPoint(m, road, i, t, c - RailFoot, 0.0), RailPoint(m, road, i, t, c + RailFoot, 0.0), RailPoint(m, road, i, t, c - RailTop, RailTopY), RailPoint(m, road, i, t, c + RailTop, RailTopY), t == a ? -along : along);
				}
			}
		}

		/// <summary>A point <paramref name="off"/> left of the trunk's centre at fraction t of piece i, <paramref name="up"/> over its surface.</summary>
		private static Vector3 RailPoint(Mesher m, Network.Road road, int i, double t, double off, double up)
		{
			double s = road.S[i] * (1.0 - t) + road.S[i + 1] * t;
			Network.Point(road, i, t, off / Network.HalfAt(road, s), 0.0, out double x, out double z, out double y);
			return new Vector3((float)(x - m.Ox), (float)(y + Network.Lift + up), (float)(z - m.Oz));
		}

		/// <summary>A strip of paint over fractions ta to tb of piece i, between offsets from the centre (left positive) at each end, all of one texture column.</summary>
		private static void Paint(Mesher m, Network.Road road, int i, double ta, double tb, double loA, double hiA, double loB, double hiB, float u, float lift = PaintLift)
		{
			// Each end's offsets in order: on the carriageway going the other way (side -1) they came in reversed, so the test below
			// threw every strip there away and its junction lanes were never painted.
			if (hiA < loA)
			{
				(loA, hiA) = (hiA, loA);
			}
			if (hiB < loB)
			{
				(loB, hiB) = (hiB, loB);
			}
			if (hiA - loA < 0.05 && hiB - loB < 0.05)
			{
				return;
			}
			Vector3 la = PaintAt(m, road, i, ta, hiA, lift), lb = PaintAt(m, road, i, tb, hiB, lift);
			Vector3 ra = PaintAt(m, road, i, ta, loA, lift), rb = PaintAt(m, road, i, tb, loB, lift);
			float va = V(road, i, ta), vb = V(road, i, tb);
			m.Quad(Paving(RoadKind.Trunk), la, lb, ra, rb, new Vector2(u, va), new Vector2(u, vb), new Vector2(u, va), new Vector2(u, vb));
		}

		/// <summary>A point <paramref name="off"/> left of the trunk's centre at fraction t of piece i, on its surface and <paramref name="lift"/> over it.</summary>
		private static Vector3 PaintAt(Mesher m, Network.Road road, int i, double t, double off, float lift)
		{
			return RailPoint(m, road, i, t, off, lift);
		}

		/// <summary>The road's surface over fractions a to b of piece i, and a bridge's sides and parapets; the trunk's grass median in
		/// <paramref name="grass"/>.</summary>
		private static void Strip(Mesher m, Mesher grass, Network.Road road, int i, double a, double b, bool bridge)
		{
			if (road.Wide > 0.0 && !bridge)
			{
				double sa = road.S[i] * (1.0 - a) + road.S[i + 1] * a, sb = road.S[i] * (1.0 - b) + road.S[i + 1] * b;
				if (sb > road.WideA0 && sa < road.WideB1)
				{
					WideStrip(m, road, i, a, b);
					return;
				}
			}
			Vector3 la = m.At(road, i, a, 1, 0.0), lb = m.At(road, i, b, 1, 0.0);
			Vector3 ra = m.At(road, i, a, -1, 0.0), rb = m.At(road, i, b, -1, 0.0);
			float va = V(road, i, a), vb = V(road, i, b);
			if (road.Kind == RoadKind.Trunk)
			{
				// The carriageways either side of the median, and the median's grass between them a part of its own (the owner: it
				// handled as the road did). The texture's columns run from the left edge, a unit each.
				float uIn = (float)((TrunkLanes.Half - TrunkLanes.MedianHalf) / TrunkLanes.Width), uOut = 1f - uIn;
				Vector3 ia = RailPoint(m, road, i, a, TrunkLanes.MedianHalf, 0.0), ib = RailPoint(m, road, i, b, TrunkLanes.MedianHalf, 0.0);
				Vector3 ja = RailPoint(m, road, i, a, -TrunkLanes.MedianHalf, 0.0), jb = RailPoint(m, road, i, b, -TrunkLanes.MedianHalf, 0.0);
				int mat = Paving(road.Kind);
				m.Quad(mat, la, lb, ia, ib, new Vector2(0f, va), new Vector2(0f, vb), new Vector2(uIn, va), new Vector2(uIn, vb));
				grass.Quad(mat, ia, ib, ja, jb, new Vector2(uIn, va), new Vector2(uIn, vb), new Vector2(uOut, va), new Vector2(uOut, vb));
				m.Quad(mat, ja, jb, ra, rb, new Vector2(uOut, va), new Vector2(uOut, vb), new Vector2(1f, va), new Vector2(1f, vb));
			}
			else
			{
				m.Quad(Paving(road.Kind), la, lb, ra, rb, new Vector2(0f, va), new Vector2(0f, vb), new Vector2(1f, va), new Vector2(1f, vb));
			}
			if (bridge && Covered(road, i, out bool first, out bool last))
			{
				CoveredPiece(m, road, i, a, b, first && a <= 0.0, last && b >= 1.0);
			}
			else if (bridge)
			{
				// The deck's sides, 3 deep, and a parapet 1.4 high along each edge, seen from both sides.
				Vector3 down = Vector3.down * 3f, upward = Vector3.up * 1.4f;
				m.Wall(Concrete, la + down, lb + down, la, lb);
				m.Wall(Concrete, ra + down, rb + down, ra, rb);
				m.Wall(Concrete, la, lb, la + upward, lb + upward);
				m.Wall(Concrete, ra, rb, ra + upward, rb + upward);
			}
		}

		/// <summary>The texture columns either side of a two-lane road's centre line that the middle of a road widened for a bay replaces
		/// (<see cref="TurnBays.MiddleExtra"/>): the half texture left of them, and right.</summary>
		private const int MiddleCols = 2;

		/// <summary>
		/// Fractions a to b of piece i of a road widened for a left-turn bay (<see cref="TurnBays"/>): in steps, so the tapers come out
		/// as slants; each step's left half of the texture (edge line, shoulder, lane) pushed out to the left edge, its right half to the
		/// right edge, and between them the middle (<see cref="TurnBays.MiddleHalf"/>) laid in plain asphalt at the texture's scale, with
		/// its lines painted over it (<see cref="BayPaint"/>). Where the road is not widened, the texture across as usual.
		/// </summary>
		private static void WideStrip(Mesher m, Network.Road road, int i, double a, double b)
		{
			double sa = road.S[i], sb = road.S[i + 1];
			int steps = Math.Max(1, (int)Math.Ceiling((b - a) * (sb - sa) / 6.0));
			int w = TextureWidth(road.Kind), half = w / 2;
			int mat = Paving(road.Kind);
			for (int k = 0; k < steps; k++)
			{
				double ta = a + (b - a) * k / steps, tb = a + (b - a) * (k + 1) / steps;
				double ma = TurnBays.MiddleHalf(road, sa + (sb - sa) * ta), mb = TurnBays.MiddleHalf(road, sa + (sb - sa) * tb);
				Vector3 la = m.At(road, i, ta, 1, 0.0), lb = m.At(road, i, tb, 1, 0.0);
				Vector3 ra = m.At(road, i, ta, -1, 0.0), rb = m.At(road, i, tb, -1, 0.0);
				float va = V(road, i, ta), vb = V(road, i, tb);
				if (ma <= 0.0 && mb <= 0.0)
				{
					m.Quad(mat, la, lb, ra, rb, new Vector2(0f, va), new Vector2(0f, vb), new Vector2(1f, va), new Vector2(1f, vb));
					continue;
				}
				// The middle at least the two columns it replaces, so it meets the texture's halves where the widening begins.
				ma = Math.Max(ma, MiddleCols * 0.5);
				mb = Math.Max(mb, MiddleCols * 0.5);
				float uLeft = (float)(half - MiddleCols / 2) / w, uRight = (float)(half + MiddleCols / 2) / w;
				Vector3 ia = RailPoint(m, road, i, ta, ma, 0.0), ib = RailPoint(m, road, i, tb, mb, 0.0);
				Vector3 ja = RailPoint(m, road, i, ta, -ma, 0.0), jb = RailPoint(m, road, i, tb, -mb, 0.0);
				m.Quad(mat, la, lb, ia, ib, new Vector2(0f, va), new Vector2(0f, vb), new Vector2(uLeft, va), new Vector2(uLeft, vb));
				m.Quad(mat, ja, jb, ra, rb, new Vector2(uRight, va), new Vector2(uRight, vb), new Vector2(1f, va), new Vector2(1f, vb));
				PaveMiddle(m, road, i, ta, tb, -ma, ma, -mb, mb, mat, w);
			}
		}

		/// <summary>A paved class's texture width in texels (a unit each): its paved width.</summary>
		private static int TextureWidth(RoadKind kind)
		{
			switch (kind)
			{
				case RoadKind.Trunk: return TrunkLanes.Width;
				case RoadKind.Primary: return 28;
				case RoadKind.Secondary: return 24;
				case RoadKind.Street: return 20;
				default: return 15;
			}
		}

		/// <summary>
		/// Plain asphalt of material <paramref name="mat"/> (a texture <paramref name="w"/> texels across) over fractions ta to tb of piece i
		/// between offsets from the centre at each end, at the texture's own scale: strips under <see cref="AsphaltCols"/> wide, each
		/// sampling the plain columns from 3 (clear of the edge lines of the two-lane textures).
		/// </summary>
		private static void PaveMiddle(Mesher m, Network.Road road, int i, double ta, double tb, double loA, double hiA, double loB, double hiB, int mat, int w)
		{
			double wa = hiA - loA, wb = hiB - loB;
			int n = Math.Max(1, (int)Math.Ceiling(Math.Max(wa, wb) / AsphaltCols));
			float va = V(road, i, ta), vb = V(road, i, tb);
			float u0 = 3f / w;
			for (int k = 0; k < n; k++)
			{
				double a0 = loA + wa * k / n, a1 = loA + wa * (k + 1) / n, b0 = loB + wb * k / n, b1 = loB + wb * (k + 1) / n;
				Vector3 la = RailPoint(m, road, i, ta, a1, 0.0), lb = RailPoint(m, road, i, tb, b1, 0.0);
				Vector3 ra = RailPoint(m, road, i, ta, a0, 0.0), rb = RailPoint(m, road, i, tb, b0, 0.0);
				m.Quad(mat, la, lb, ra, rb, new Vector2(u0 + (float)((a1 - a0) / w), va), new Vector2(u0 + (float)((b1 - b0) / w), vb), new Vector2(u0, va), new Vector2(u0, vb));
			}
		}

		/// <summary>A bay's white line is dotted this far from its far end (where cars move in), solid from there to the stop line.</summary>
		private const double BayDotted = 20.0;

		/// <summary>
		/// The lines of a road widened for a left-turn bay over piece i (<see cref="TurnBays"/>): along each edge of the middle between the
		/// through lanes a yellow line (a painted median, the lines coming together over the tapers), except along the bay's side by its
		/// through lane, where the line is white (dotted where cars move in, solid up to the stop line); a left arrow painted in the bay
		/// short of the stop line. No lines across the junctions' mouths. Painted from the trunk's texture's columns, as the trunk's bays.
		/// </summary>
		private static void BayPaint(Mesher m, Network.Road road, int i, List<(double t0, double t1)> spans)
		{
			double sa = road.S[i], sb = road.S[i + 1];
			if (sb <= sa || sb <= road.WideA0 || sa >= road.WideB1)
			{
				return;
			}
			int r = Network.Roads.IndexOf(road);
			foreach ((double t0, double t1) in spans)
			{
				double a = Math.Max(t0, (road.WideA0 - sa) / (sb - sa)), b = Math.Min(t1, (road.WideB1 - sa) / (sb - sa));
				if (b <= a)
				{
					continue;
				}
				int steps = Math.Max(1, (int)Math.Ceiling((b - a) * (sb - sa) / 6.0));
				for (int k = 0; k < steps; k++)
				{
					double ta = a + (b - a) * k / steps, tb = a + (b - a) * (k + 1) / steps;
					double s0 = sa + (sb - sa) * ta, s1 = sa + (sb - sa) * tb, mid = (s0 + s1) * 0.5;
					if (TurnBays.Mouth(r, mid))
					{
						continue;
					}
					double ma = Math.Max(TurnBays.MiddleHalf(road, s0), MiddleCols * 0.5) - 0.5, mb = Math.Max(TurnBays.MiddleHalf(road, s1), MiddleCols * 0.5) - 0.5;
					for (int side = -1; side <= 1; side += 2)
					{
						if (TurnBays.WhiteSide(r, mid) == side)
						{
							continue;
						}
						Paint(m, road, i, ta, tb, side * ma - 0.5, side * ma + 0.5, side * mb - 0.5, side * mb + 0.5, TrunkYellow, PaintLift);
					}
				}
				foreach (TurnBays.Bay bay in TurnBays.Bays)
				{
					if (bay.Road != r || bay.S1 <= sa || bay.S0 >= sb)
					{
						continue;
					}
					// The white line by the through lane, on the bay's right (traffic keeps right; the road's left is positive).
					int white = -bay.Dir;
					double off = white * (TurnBays.MiddleHalf(road, (bay.S0 + bay.S1) * 0.5) - 0.5);
					double solid0 = bay.Dir > 0 ? bay.S0 + BayDotted : bay.S0, solid1 = bay.Dir > 0 ? bay.S1 : bay.S1 - BayDotted;
					WhiteLine(m, road, i, a, b, solid0, solid1, off);
					for (double d = 0.0; d + DotOn <= BayDotted; d += DotOn + DotOff)
					{
						double d0 = bay.Dir > 0 ? bay.S0 + d : bay.S1 - d - DotOn;
						WhiteLine(m, road, i, a, b, d0, d0 + DotOn, off);
					}
					BayArrow(m, road, i, a, b, bay);
				}
			}
		}

		/// <summary>The bay's left arrow, back from its stop end: a shaft up the bay's middle, bending left at its head.</summary>
		private static void BayArrow(Mesher m, Network.Road road, int i, double a, double b, TurnBays.Bay bay)
		{
			double sa = road.S[i], sb = road.S[i + 1];
			// Along the bay from its stop end (u, growing back toward the cars coming), across it to their left (v): to road coordinates.
			double end = bay.Dir > 0 ? bay.S1 : bay.S0;
			(double s, double off) At(double u, double v) => (end - bay.Dir * u, bay.Dir * v);
			// The shaft (1.2 wide, 9 long), then the head: a bar to the left at the shaft's front, ending in a point.
			(double u0, double u1, double v0a, double v1a, double v0b, double v1b)[] parts =
			{
				(14.0, 5.0, -0.6, 0.6, -0.6, 0.6),
				(7.0, 5.0, 0.6, 3.0, 0.6, 3.0),
				(8.6, 6.0, 3.0, 3.0, 3.0, 5.6),
				(6.0, 3.4, 3.0, 5.6, 3.0, 3.0),
			};
			foreach ((double u0, double u1, double v0a, double v1a, double v0b, double v1b) in parts)
			{
				(double s0, double o0a) = At(u0, v0a);
				(double s1, double o0b) = At(u1, v0b);
				double o1a = At(u0, v1a).off, o1b = At(u1, v1b).off;
				double t0 = (s0 - sa) / (sb - sa), t1 = (s1 - sa) / (sb - sa);
				if (t0 > t1)
				{
					(t0, t1) = (t1, t0);
					(o0a, o0b) = (o0b, o0a);
					(o1a, o1b) = (o1b, o1a);
				}
				// Clipped to the drawn fractions of this piece (a piece's end may run through the arrow).
				double c0 = Math.Max(t0, a), c1 = Math.Min(t1, b);
				if (c1 - c0 <= 1e-6)
				{
					continue;
				}
				double f0 = (c0 - t0) / (t1 - t0), f1 = (c1 - t0) / (t1 - t0);
				Paint(m, road, i, c0, c1, o0a + (o0b - o0a) * f0, o1a + (o1b - o1a) * f0, o0a + (o0b - o0a) * f1, o1a + (o1b - o1a) * f1, TrunkSolid, PaintLift * 2f);
			}
		}

		/// <summary>
		/// Whether piece i (on a bridge) is part of a covered bridge: a lane's, its deck no longer than <see cref="CoveredLongest"/>, as
		/// the back roads' timber bridges over the streams are (the owner's ask); and whether it is the deck's first or last piece, where
		/// the roof ends in a gable over the portal.
		/// </summary>
		internal static bool Covered(Network.Road road, int i, out bool first, out bool last)
		{
			first = last = false;
			if (road.Kind != RoadKind.Lane || !road.Bridge[i] || !road.Bridge[i + 1])
			{
				return false;
			}
			int a = i, b = i + 1;
			while (a > 0 && road.Bridge[a - 1])
			{
				a--;
			}
			while (b < road.Count - 1 && road.Bridge[b + 1])
			{
				b++;
			}
			first = a == i;
			last = b == i + 1;
			return road.S[b] - road.S[a] <= CoveredLongest;
		}

		/// <summary>
		/// Fractions a to b of a covered bridge's piece i: timber beams along the deck's sides, a boarded wall along each edge with an
		/// open band under the eaves (posts across it at the piece's ends), the pitched roof over both, its eaves out past the walls;
		/// a boarded gable over the portal at the deck's ends. All seen from both sides.
		/// </summary>
		private static void CoveredPiece(Mesher m, Network.Road road, int i, double a, double b, bool first, bool last)
		{
			Vector3 la = m.At(road, i, a, 1, 0.0), lb = m.At(road, i, b, 1, 0.0);
			Vector3 ra = m.At(road, i, a, -1, 0.0), rb = m.At(road, i, b, -1, 0.0);
			float sa = (float)(road.S[i] * (1.0 - a) + road.S[i + 1] * a) / 4f, sb = (float)(road.S[i] * (1.0 - b) + road.S[i + 1] * b) / 4f;
			Vector3 down = Vector3.down * 3f, boards = Vector3.up * CoveredBoards, eaves = Vector3.up * CoveredEaves;
			foreach ((Vector3 p, Vector3 q, int side) in new[] { (la, lb, 1), (ra, rb, -1) })
			{
				m.Panel(Boards, p + down, q + down, p, q, sa, sb, 0f, 0.75f);
				m.Panel(Boards, p, q, p + boards, q + boards, sa, sb, 0f, CoveredBoards / 4f);
				// Posts across the open band, at the piece's ends.
				foreach ((Vector3 at, double t) in new[] { (p, a), (q, b) })
				{
					if (t > 0.0 && t < 1.0)
					{
						continue;
					}
					Vector3 along = (q - p).normalized * 0.4f;
					m.Panel(Boards, at - along + boards, at + along + boards, at - along + eaves, at + along + eaves, 0f, 0.2f, 0f, 1.2f);
				}
			}
			// The roof: from each eave, out past its wall, up to the ridge over the middle.
			Vector3 oa = m.At(road, i, a, 1, CoveredOver) + eaves, ob = m.At(road, i, b, 1, CoveredOver) + eaves;
			Vector3 pa = m.At(road, i, a, -1, CoveredOver) + eaves, pb = m.At(road, i, b, -1, CoveredOver) + eaves;
			float rise = (float)(road.Half + CoveredOver) * CoveredPitch;
			Vector3 ca = (oa + pa) * 0.5f + Vector3.up * rise, cb = (ob + pb) * 0.5f + Vector3.up * rise;
			m.Panel(Shingles, oa, ob, ca, cb, sa, sb, 0f, 2f);
			m.Panel(Shingles, pa, pb, ca, cb, sa, sb, 0f, 2f);
			// The gables over the portals, under the roof: from where the roof crosses each wall up to the ridge.
			Vector3 wall = eaves + Vector3.up * (CoveredOver * CoveredPitch);
			if (first)
			{
				m.Gable(Boards, la + wall, ra + wall, ca);
			}
			if (last)
			{
				m.Gable(Boards, lb + wall, rb + wall, cb);
			}
		}

		/// <summary>The paved mesh's material for a class: its own, but the hill climb is surfaced as a lane is.</summary>
		private static int Paving(RoadKind kind)
		{
			return kind == RoadKind.Climb ? (int)RoadKind.Lane : (int)kind;
		}

		private static float V(Network.Road road, int i, double t)
		{
			return (float)((road.S[i] * (1.0 - t) + road.S[i + 1] * t) / TextureLength);
		}

		/// <summary>
		/// The slanted end of a cut, where one edge is cut further along the road than the other: a fan from the corner where the
		/// full-width surface ends (<paramref name="apex"/>, on <paramref name="side"/>) over the other edge's points from
		/// <paramref name="from"/> to <paramref name="to"/>, in 2-unit steps.
		/// </summary>
		private static void Fan(Mesher m, Network.Road road, double apex, int side, double from, double to)
		{
			if (to <= from)
			{
				return;
			}
			Network.Locate(road, apex, out int ai, out double at);
			Vector3 tip = m.At(road, ai, at, side, 0.0);
			float va = V(road, ai, at);
			float ua = side > 0 ? 0f : 1f, uo = 1f - ua;
			int steps = Math.Max(1, (int)Math.Ceiling((to - from) / 2.0));
			Network.Locate(road, from, out int pi, out double pt);
			Vector3 prev = m.At(road, pi, pt, -side, 0.0);
			float pv = V(road, pi, pt);
			for (int k = 1; k <= steps; k++)
			{
				double s = k == steps ? to : from + (to - from) * k / steps;
				Network.Locate(road, s, out int ni, out double nt);
				Vector3 next = m.At(road, ni, nt, -side, 0.0);
				float nv = V(road, ni, nt);
				m.Triangle(Paving(road.Kind), tip, prev, next, new Vector2(ua, va), new Vector2(uo, pv), new Vector2(uo, nv));
				prev = next;
				pv = nv;
			}
		}

		/// <summary>
		/// The verge on one side over fractions a to b of piece i: from the road's edge to <see cref="Network.Verge"/> beyond it, where it
		/// lies just over the drawn ground, with a middle row that never dips under the ground.
		/// </summary>
		private static void Verge(Mesher m, Network.Road road, int i, double a, double b, int side, TerrainGrid terrain)
		{
			Section(m, road, i, a, side, terrain, out Vector3 ia, out Vector3 ma, out Vector3 oa, out double _, out double _);
			Section(m, road, i, b, side, terrain, out Vector3 ib, out Vector3 mb, out Vector3 ob, out double _, out double _);
			float va = V(road, i, a), vb = V(road, i, b);
			if (!Twisted(ia, ib, ma, mb))
			{
				m.Quad(0, ia, ib, ma, mb, new Vector2(0f, va), new Vector2(0f, vb), new Vector2(0.5f, va), new Vector2(0.5f, vb));
			}
			if (!Twisted(ma, mb, oa, ob))
			{
				m.Quad(0, ma, mb, oa, ob, new Vector2(0.5f, va), new Vector2(0.5f, vb), new Vector2(1f, va), new Vector2(1f, vb));
			}
		}

		/// <summary>
		/// Whether a quad from edge (a, b) to edge (c, d) crosses over itself seen from above, its two triangles facing opposite ways.
		/// On the inside of a sharp joint (<see cref="Network.Joints"/>) both roads take the side halfway round the bend, so just past
		/// it the verge's outer edge swings round faster than the road runs on and the ribbon folds back on itself: the fold is
		/// covered by the ribbon's own layers either side of it, so it is left out (it was drawn facing down).
		/// </summary>
		private static bool Twisted(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
		{
			float first = Vector3.Cross(b - a, c - a).y, second = Vector3.Cross(b - c, d - c).y;
			return first * second < 0f;
		}

		/// <summary>
		/// The verge's cross-section at fraction t of piece i: its inner edge (the road's edge), middle and outer edge, relative to the
		/// mesher's corner, and the outer edge's world position. Shared with tools/meshcheck, which checks the steps at both edges.
		/// </summary>
		internal static void Section(Mesher m, Network.Road road, int i, double t, int side, TerrainGrid terrain, out Vector3 inner, out Vector3 middle, out Vector3 outer, out double wx, out double wz)
		{
			float lift = (float)Network.Lift;
			inner = m.At(road, i, t, side, 0.0);
			Network.Point(road, i, t, side, Network.Verge * 0.5, out double mx, out double mz, out double _);
			Network.Point(road, i, t, side, Network.Verge, out wx, out wz, out double _);
			double outerY = terrain.At(wx, wz) + VergeLift;
			double middleY = Math.Max((inner.y + outerY) * 0.5, terrain.At(mx, mz) + VergeLift);
			middle = new Vector3((float)(mx - m.Ox), (float)middleY, (float)(mz - m.Oz));
			outer = new Vector3((float)(wx - m.Ox), (float)outerY, (float)(wz - m.Oz));
		}

		/// <summary>Collects a mesh relative to a tile's corner, one triangle list per material.</summary>
		internal sealed class Mesher
		{
			internal readonly double Ox;
			internal readonly double Oz;
			private readonly List<Vector3> v = new List<Vector3>();
			private readonly List<Vector3> n = new List<Vector3>();
			private readonly List<Vector2> uv = new List<Vector2>();
			private readonly List<int>[] tris;

			internal Mesher(double ox, double oz, int materials)
			{
				Ox = ox;
				Oz = oz;
				tris = new List<int>[materials];
				for (int k = 0; k < materials; k++)
				{
					tris[k] = new List<int>();
				}
			}

			/// <summary>A point of the drawn surface (<see cref="Network.Point"/>) relative to the corner, in the scene's heights.</summary>
			internal Vector3 At(Network.Road road, int i, double t, int side, double beyond)
			{
				Network.Point(road, i, t, side, beyond, out double x, out double z, out double y);
				return new Vector3((float)(x - Ox), (float)(y + Network.Lift), (float)(z - Oz));
			}

			internal void Quad(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud)
			{
				RoadMesh.Quad(v, n, uv, tris[material], a, b, c, d, ua, ub, uc, ud, true);
			}

			internal void Wall(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
			{
				RoadMesh.Wall(v, n, uv, tris[material], a, b, c, d);
			}

			/// <summary>
			/// A quad a, b (one edge) to c, d (the other) seen from one side only, the side toward <paramref name="toward"/>: a solid's
			/// face (a K-rail's), so its flat top has no copy facing down. Nothing if it has no area (no zero normal: a glow).
			/// </summary>
			internal void Face(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 toward)
			{
				Vector3 normal = Vector3.Cross(b - a, c - a);
				if (normal.sqrMagnitude < 1e-8f)
				{
					normal = Vector3.Cross(d - b, c - b);
				}
				if (normal.sqrMagnitude < 1e-8f)
				{
					return;
				}
				normal = normal.normalized;
				if (Vector3.Dot(normal, toward) < 0f)
				{
					normal = -normal;
				}
				int i = v.Count;
				v.Add(a);
				v.Add(b);
				v.Add(c);
				v.Add(d);
				uv.Add(new Vector2(0f, 0f));
				uv.Add(new Vector2(1f, 0f));
				uv.Add(new Vector2(0f, 1f));
				uv.Add(new Vector2(1f, 1f));
				for (int k = 0; k < 4; k++)
				{
					n.Add(normal);
				}
				RoadMesh.Triangle(tris[material], v, i, i + 1, i + 2, normal);
				RoadMesh.Triangle(tris[material], v, i + 2, i + 1, i + 3, normal);
			}

			/// <summary>A quad a, b, c, d (as <see cref="Wall"/>), seen from both sides, its texture from u0 to u1 along a-b and v0 to v1 up a-c.</summary>
			internal void Panel(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u0, float u1, float v0, float v1)
			{
				Vector2 ua = new Vector2(u0, v0), ub = new Vector2(u1, v0), uc = new Vector2(u0, v1), ud = new Vector2(u1, v1);
				for (int side = 0; side < 2; side++)
				{
					Vector3 normal = Vector3.Cross(b - a, c - a).normalized * (side == 0 ? 1f : -1f);
					int k = v.Count;
					v.Add(a);
					v.Add(b);
					v.Add(c);
					v.Add(d);
					uv.Add(ua);
					uv.Add(ub);
					uv.Add(uc);
					uv.Add(ud);
					for (int j = 0; j < 4; j++)
					{
						n.Add(normal);
					}
					RoadMesh.Triangle(tris[material], v, k, k + 1, k + 2, normal);
					RoadMesh.Triangle(tris[material], v, k + 2, k + 1, k + 3, normal);
				}
			}

			/// <summary>A triangle a, b, c seen from both sides (a gable), its texture laid flat across it.</summary>
			internal void Gable(int material, Vector3 a, Vector3 b, Vector3 c)
			{
				float w = (b - a).magnitude / 4f, h = (c - (a + b) * 0.5f).magnitude / 4f;
				for (int side = 0; side < 2; side++)
				{
					Vector3 normal = Vector3.Cross(b - a, c - a).normalized * (side == 0 ? 1f : -1f);
					int k = v.Count;
					v.Add(a);
					v.Add(b);
					v.Add(c);
					uv.Add(new Vector2(0f, 0f));
					uv.Add(new Vector2(w, 0f));
					uv.Add(new Vector2(w * 0.5f, h));
					for (int j = 0; j < 3; j++)
					{
						n.Add(normal);
					}
					RoadMesh.Triangle(tris[material], v, k, k + 1, k + 2, normal);
				}
			}

			/// <summary>A triangle facing up.</summary>
			internal void Triangle(int material, Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc)
			{
				Vector3 normal = Vector3.Cross(b - a, c - a);
				if (normal.sqrMagnitude < 1e-10f)
				{
					return;
				}
				normal = normal.normalized;
				if (normal.y < 0f)
				{
					normal = -normal;
				}
				int k = v.Count;
				v.Add(a);
				v.Add(b);
				v.Add(c);
				uv.Add(ua);
				uv.Add(ub);
				uv.Add(uc);
				n.Add(normal);
				n.Add(normal);
				n.Add(normal);
				RoadMesh.Triangle(tris[material], v, k, k + 1, k + 2, normal);
			}

			internal RoadMeshData Done()
			{
				if (v.Count == 0)
				{
					return null;
				}
				int[][] t = new int[tris.Length][];
				for (int k = 0; k < tris.Length; k++)
				{
					t[k] = tris[k].ToArray();
				}
				return new RoadMeshData { Vertices = v.ToArray(), Normals = n.ToArray(), Uv = uv.ToArray(), Triangles = t };
			}
		}

		/// <summary>A quad a-b (one edge) to c-d (the other), facing up if <paramref name="up"/>.</summary>
		private static void Quad(List<Vector3> v, List<Vector3> n, List<Vector2> uv, List<int> tris, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, bool up)
		{
			int i = v.Count;
			v.Add(a);
			v.Add(b);
			v.Add(c);
			v.Add(d);
			uv.Add(ua);
			uv.Add(ub);
			uv.Add(uc);
			uv.Add(ud);
			// From the corner a, else (two corners at one place: a strip of paint narrowing to nothing at a taper's end) across the
			// diagonals, else straight up. A zero normal is NaN in the lighting, and NaN pixels blew up white through the bloom: a
			// glowing patch in the trunk's median at every junction lane's end (the owner's screenshot).
			Vector3 normal = Vector3.Cross(b - a, c - a);
			if (normal.sqrMagnitude < 1e-10f)
			{
				normal = Vector3.Cross(d - a, b - c);
			}
			normal = normal.sqrMagnitude < 1e-10f ? Vector3.up : normal.normalized;
			if (up && normal.y < 0f)
			{
				normal = -normal;
			}
			n.Add(normal);
			n.Add(normal);
			n.Add(normal);
			n.Add(normal);
			Triangle(tris, v, i, i + 1, i + 2, normal);
			Triangle(tris, v, i + 2, i + 1, i + 3, normal);
		}

		/// <summary>An upright strip from the bottom edge (a, b) to the top edge (c, d), drawn on both sides.</summary>
		private static void Wall(List<Vector3> v, List<Vector3> n, List<Vector2> uv, List<int> tris, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
		{
			Vector2 u0 = new Vector2(0f, 0f), u1 = new Vector2(1f, 0f), u2 = new Vector2(0f, 1f), u3 = new Vector2(1f, 1f);
			for (int side = 0; side < 2; side++)
			{
				int i = v.Count;
				v.Add(a);
				v.Add(b);
				v.Add(c);
				v.Add(d);
				uv.Add(u0);
				uv.Add(u1);
				uv.Add(u2);
				uv.Add(u3);
				Vector3 normal = Vector3.Cross(b - a, c - a).normalized * (side == 0 ? 1f : -1f);
				n.Add(normal);
				n.Add(normal);
				n.Add(normal);
				n.Add(normal);
				Triangle(tris, v, i, i + 1, i + 2, normal);
				Triangle(tris, v, i + 2, i + 1, i + 3, normal);
			}
		}

		/// <summary>Adds a triangle facing along <paramref name="facing"/> (Unity draws clockwise as seen from the front).</summary>
		private static void Triangle(List<int> list, List<Vector3> v, int a, int b, int c, Vector3 facing)
		{
			Vector3 n = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
			list.Add(a);
			if (Vector3.Dot(n, facing) >= 0f)
			{
				list.Add(b);
				list.Add(c);
			}
			else
			{
				list.Add(c);
				list.Add(b);
			}
		}

		// ---- looks -------------------------------------------------------------------------------------------------

		/// <summary>The paved mesh's materials (Trunk to Lane, then concrete), on the given lit shader.</summary>
		internal static Material[] Materials(Shader shader)
		{
			Color white = new Color(0.86f, 0.86f, 0.82f);
			return new[]
			{
				Make(shader, Trunk(), "OpenWorld Trunk Road"),
				Make(shader, TwoLane(28, new Color(0.29f, 0.29f, 0.31f), 2, white, 25), "OpenWorld Main Road"),
				Make(shader, TwoLane(24, new Color(0.31f, 0.31f, 0.32f), 1, white, 15), "OpenWorld Minor Road"),
				Make(shader, TwoLane(20, new Color(0.26f, 0.26f, 0.28f), -1, white, 12), "OpenWorld Street"),
				Make(shader, Lane(), "OpenWorld Lane"),
				Make(shader, Blank(8, 8, new Color(0.58f, 0.57f, 0.54f), true), "OpenWorld Concrete"),
				Make(shader, Planks(), "OpenWorld Covered Bridge Boards"),
				Make(shader, Shingle(), "OpenWorld Covered Bridge Roof"),
			};
		}

		/// <summary>A covered bridge's boards: upright planks in barn red, weathered, a dark seam between each; 4 units a repeat each way.</summary>
		private static Texture2D Planks()
		{
			Texture2D t = Blank(16, 16, new Color(0.55f, 0.19f, 0.14f), false);
			t.wrapModeU = TextureWrapMode.Repeat;
			for (int y = 0; y < 16; y++)
			{
				for (int x = 0; x < 16; x++)
				{
					float worn = ((int)(Noise.Mix((ulong)(x / 4) * 7919UL + (ulong)y * 104729UL) >> 61) - 3.5f) * 0.02f;
					Color c = x % 4 == 0 ? new Color(0.30f, 0.11f, 0.09f) : new Color(0.55f + worn, 0.19f + worn * 0.5f, 0.14f + worn * 0.5f);
					t.SetPixel(x, y, c);
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>A covered bridge's roof: rows of dark grey wooden shingles, each row's joints offset from the last's.</summary>
		private static Texture2D Shingle()
		{
			Texture2D t = Blank(16, 16, new Color(0.30f, 0.29f, 0.28f), false);
			t.wrapModeU = TextureWrapMode.Repeat;
			for (int y = 0; y < 16; y++)
			{
				for (int x = 0; x < 16; x++)
				{
					int row = y / 4;
					bool edge = y % 4 == 0 || (x + row * 2) % 5 == 0;
					float tone = ((int)(Noise.Mix((ulong)(((x + row * 2) / 5) * 31 + row * 977)) >> 61) - 3.5f) * 0.015f;
					t.SetPixel(x, y, edge ? new Color(0.18f, 0.17f, 0.17f) : new Color(0.31f + tone, 0.30f + tone, 0.29f + tone));
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>
		/// The unpaved ribbons' materials, in submesh order, at 4 pixels a unit across and 2 along (the ground's texture is a pixel to 2
		/// units, far too coarse for ruts): a farm track (grass at its soft edges, two dirt ruts, a grass strip between them) and a
		/// footpath (pale gravel, grass at its edges); the rally stage (loose gravel, two darker lines worn by the cars, loose stones
		/// thrown to the edges); a drive (gravel with two lines worn by the cars and a paler, looser middle, grass at its edges).
		/// </summary>
		internal static Material[] TrackMaterials(Shader shader)
		{
			Color grass = new Color(0.40f, 0.52f, 0.28f), dirt = new Color(0.50f, 0.40f, 0.29f), rut = new Color(0.42f, 0.33f, 0.24f), gravel = new Color(0.66f, 0.62f, 0.54f);
			double trackAcross = Network.HalfOf(RoadKind.Track) + Network.EdgeOf(RoadKind.Track), pathAcross = Network.HalfOf(RoadKind.Path) + Network.EdgeOf(RoadKind.Path);
			Texture2D track = Unpaved((int)(trackAcross * 8.0), Network.EdgeOf(RoadKind.Track) / (2.0 * trackAcross), grass, (double u) =>
			{
				// From the middle out, as a share of the ribbon's half width: grass strip, rut, dirt.
				double d = Math.Abs(u - 0.5) * 2.0 * trackAcross / Network.HalfOf(RoadKind.Track);
				return d < 0.22 ? grass * 0.92f : d < 0.64 ? rut : dirt;
			});
			Texture2D path = Unpaved((int)(pathAcross * 8.0), Network.EdgeOf(RoadKind.Path) / (2.0 * pathAcross), grass, (double u) => gravel);
			double stageAcross = Network.HalfOf(RoadKind.Rally) + Network.EdgeOf(RoadKind.Rally);
			Color loose = new Color(0.62f, 0.55f, 0.43f), worn = new Color(0.50f, 0.43f, 0.33f), thrown = new Color(0.68f, 0.62f, 0.50f);
			Texture2D stage = Unpaved((int)(stageAcross * 8.0), Network.EdgeOf(RoadKind.Rally) / (2.0 * stageAcross), grass, (double u) =>
			{
				// From the middle out, as a share of the stage's half width: loose gravel, the two lines worn by the cars, gravel, stones
				// thrown out to the edge.
				double d = Math.Abs(u - 0.5) * 2.0 * stageAcross / Network.HalfOf(RoadKind.Rally);
				return d < 0.14 ? loose : d < 0.56 ? worn : d < 0.84 ? loose : thrown;
			});
			double driveAcross = Network.HalfOf(RoadKind.Drive) + Network.EdgeOf(RoadKind.Drive);
			Color driveWorn = new Color(0.57f, 0.53f, 0.46f);
			Texture2D drive = Unpaved((int)(driveAcross * 8.0), Network.EdgeOf(RoadKind.Drive) / (2.0 * driveAcross), grass, (double u) =>
			{
				double d = Math.Abs(u - 0.5) * 2.0 * driveAcross / Network.HalfOf(RoadKind.Drive);
				return d < 0.25 ? gravel * 1.03f : d < 0.7 ? driveWorn : gravel;
			});
			return new[] { Make(shader, track, "OpenWorld Farm Track"), Make(shader, path, "OpenWorld Footpath"), Make(shader, stage, "OpenWorld Rally Stage"), Make(shader, drive, "OpenWorld Drive") };
		}

		/// <summary>
		/// An unpaved ribbon's texture, <paramref name="w"/> pixels across and 80 along (one repeat, 40 units): the surface from
		/// <paramref name="surface"/> (by share across), speckled, fading into grass over the edges (<paramref name="edge"/> of the width
		/// each side), raggedly.
		/// </summary>
		private static Texture2D Unpaved(int w, double edge, Color grass, Func<double, Color> surface)
		{
			Texture2D t = Blank(w, (int)TextureLength * 2, grass, false);
			for (int y = 0; y < t.height; y++)
			{
				for (int x = 0; x < w; x++)
				{
					double u = (x + 0.5) / w;
					ulong h = Noise.Mix((ulong)(y * w + x) * 0x9E3779B97F4A7C15UL + 23UL);
					double from = Math.Min(u, 1.0 - u);
					// The surface reaches into the edge by a ragged amount, so the edge is not a straight line.
					double reach = edge * (1.0 - 0.6 * ((Noise.Mix((ulong)(y / 2) * 0x632BE59BUL + (u < 0.5 ? 1UL : 2UL)) >> 61) / 7.0));
					Color c = from < reach ? grass : surface(u);
					float grain = ((int)(h >> 61) - 3.5f) * 0.02f;
					t.SetPixel(x, y, new Color(c.r + grain, c.g + grain, c.b + grain, 1f));
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>The sidewalks' material: a kerb stone at the road's edge, then 4-unit paving slabs, at 4 pixels a unit.</summary>
		internal static Material SidewalkMaterial(Shader shader)
		{
			Texture2D t = new Texture2D(16, 16, TextureFormat.RGBA32, true) { filterMode = FilterMode.Point, wrapModeU = TextureWrapMode.Clamp, wrapModeV = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
			for (int y = 0; y < 16; y++)
			{
				for (int x = 0; x < 16; x++)
				{
					float grain = ((int)(Noise.Mix((ulong)(y * 16 + x) + 77UL) >> 61) - 3.5f) * 0.012f;
					Color c = x < 2 ? new Color(0.74f, 0.73f, 0.70f) : x == 2 || y == 0 || x == 15 ? new Color(0.50f, 0.49f, 0.47f) : new Color(0.62f, 0.61f, 0.58f);
					t.SetPixel(x, y, new Color(c.r + grain, c.g + grain, c.b + grain, 1f));
				}
			}
			t.Apply(true);
			return Make(shader, t, "OpenWorld Sidewalk");
		}

		/// <summary>
		/// The verges' material: loose gravel, 4 pixels across (one a unit), speckled light and dark stones, a little grass creeping in
		/// at the outer edge.
		/// </summary>
		internal static Material VergeMaterial(Shader shader)
		{
			Texture2D t = Blank(4, (int)TextureLength, new Color(0.50f, 0.47f, 0.42f), false);
			for (int y = 0; y < t.height; y++)
			{
				for (int x = 0; x < 4; x++)
				{
					ulong h = Noise.Mix((ulong)(y * 4 + x) * 0x9E3779B97F4A7C15UL + 11UL);
					if ((h >> 61) == 0)
					{
						t.SetPixel(x, y, new Color(0.62f, 0.59f, 0.54f));
					}
					else if ((h >> 61) == 1)
					{
						t.SetPixel(x, y, new Color(0.40f, 0.37f, 0.33f));
					}
				}
				if ((Noise.Mix((ulong)y * 41UL + 5UL) >> 62) == 0)
				{
					t.SetPixel(3, y, new Color(0.40f, 0.47f, 0.27f));
				}
			}
			t.Apply();
			return Make(shader, t, "OpenWorld Verge");
		}

		private static Material Make(Shader shader, Texture2D texture, string name)
		{
			Material m = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };
			if (m.HasProperty("_BaseMap"))
			{
				m.SetTexture("_BaseMap", texture);
			}
			if (m.HasProperty("_MainTex"))
			{
				m.SetTexture("_MainTex", texture);
			}
			if (m.HasProperty("_BaseColor"))
			{
				m.SetColor("_BaseColor", Color.white);
			}
			if (m.HasProperty("_Color"))
			{
				m.SetColor("_Color", Color.white);
			}
			if (m.HasProperty("_Smoothness"))
			{
				m.SetFloat("_Smoothness", 0.05f);
			}
			if (m.HasProperty("_Metallic"))
			{
				m.SetFloat("_Metallic", 0f);
			}
			return m;
		}

		/// <summary>
		/// One pixel per unit across (<see cref="TrunkLanes.Width"/>) and along (40), as <see cref="TrunkLanes"/>' cross-section: a paved shoulder of <see cref="TrunkLanes.OuterShoulder"/> (room to park), two lanes of
		/// 11 (white edge line, dashed lane line), a shoulder of 2 by the median with a yellow line, and a grass median 24 wide, flush
		/// with the road (a player may drive across it). The junctions' openings and bays are painted over it (<see cref="TrunkPaint"/>),
		/// sampling its columns: <see cref="TrunkSolid"/>, <see cref="TrunkYellow"/>.
		/// </summary>
		private static Texture2D Trunk()
		{
			Color asphalt = new Color(0.27f, 0.27f, 0.29f);
			Color white = new Color(0.86f, 0.86f, 0.82f);
			Color yellow = new Color(0.85f, 0.70f, 0.20f);
			int o = TrunkLanes.Shift;
			Texture2D t = Blank(TrunkLanes.Width, (int)TextureLength, asphalt, false);
			// The median's grass (offsets within 12 of the centre), tufts lighter and darker.
			Color grass = new Color(0.36f, 0.47f, 0.24f);
			for (int y = 0; y < t.height; y++)
			{
				for (int x = 28 + o; x < 52 + o; x++)
				{
					float g = ((int)(Noise.Mix((ulong)(y * 80 + x - o) * 2654435761UL + 11UL) >> 61) - 3.5f) * 0.025f;
					t.SetPixel(x, y, new Color(grass.r + g, grass.g + g * 1.3f, grass.b + g * 0.6f));
				}
			}
			Line(t, 3 + o, white, 40);
			Line(t, 14 + o, white, 15);
			Line(t, 26 + o, yellow, 40);
			Line(t, 53 + o, yellow, 40);
			Line(t, 65 + o, white, 15);
			Line(t, 76 + o, white, 40);
			t.Apply();
			return t;
		}

		/// <summary>A two-lane road <paramref name="width"/> across: edge lines <paramref name="edge"/> in from each side (none if negative), a centre line dashed <paramref name="dash"/> of 40.</summary>
		private static Texture2D TwoLane(int width, Color asphalt, int edge, Color paint, int dash)
		{
			Texture2D t = Blank(width, (int)TextureLength, asphalt, false);
			Line(t, width / 2, paint, dash);
			if (edge >= 0)
			{
				Line(t, edge, paint, 40);
				Line(t, width - 1 - edge, paint, 40);
			}
			t.Apply();
			return t;
		}

		/// <summary>A single-track lane (15 across): worn asphalt, no markings, grass creeping in at the edges.</summary>
		private static Texture2D Lane()
		{
			Texture2D t = Blank(15, (int)TextureLength, new Color(0.33f, 0.33f, 0.32f), false);
			for (int y = 0; y < t.height; y++)
			{
				if ((Noise.Mix((ulong)y * 31UL) >> 62) == 0)
				{
					t.SetPixel(0, y, new Color(0.38f, 0.46f, 0.26f));
				}
				if ((Noise.Mix((ulong)y * 57UL + 3UL) >> 62) == 0)
				{
					t.SetPixel(14, y, new Color(0.38f, 0.46f, 0.26f));
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>A texture of one colour with a little grain, point-filtered like the game's own, repeating along the road.</summary>
		private static Texture2D Blank(int w, int h, Color c, bool apply)
		{
			Texture2D t = new Texture2D(w, h, TextureFormat.RGBA32, false)
			{
				filterMode = FilterMode.Point,
				wrapModeU = TextureWrapMode.Clamp,
				wrapModeV = TextureWrapMode.Repeat,
				hideFlags = HideFlags.HideAndDontSave,
			};
			Color[] pixels = new Color[w * h];
			for (int i = 0; i < pixels.Length; i++)
			{
				float grain = ((int)(Noise.Mix((ulong)i) >> 61) - 3.5f) * 0.012f;
				pixels[i] = new Color(c.r + grain, c.g + grain, c.b + grain, 1f);
			}
			t.SetPixels(pixels);
			if (apply)
			{
				t.Apply();
			}
			return t;
		}

		private static void Fill(Texture2D t, int x0, int x1, Color c)
		{
			for (int y = 0; y < t.height; y++)
			{
				for (int x = x0; x < x1; x++)
				{
					t.SetPixel(x, y, c);
				}
			}
		}

		/// <summary>A one-pixel line along the road at column x, on for <paramref name="on"/> of every 40.</summary>
		private static void Line(Texture2D t, int x, Color c, int on)
		{
			for (int y = 0; y < t.height; y++)
			{
				if (y < on)
				{
					t.SetPixel(x, y, c);
				}
			}
		}
	}
}
