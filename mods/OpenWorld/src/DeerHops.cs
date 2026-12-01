using System;
using System.Collections.Generic;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// Deer bounding over the highway's rails (the owner, 2026-12-01: deer on the highway): a deer crossing the trunk at its crossing place
	/// passes over the guard rail on either verge where one is laid (<see cref="GuardRails"/>) and both K-rails where the median has them
	/// (<see cref="TrunkLanes.Rails"/>), and is lifted over each in an arc of <see cref="Height"/> at the rail, falling to nothing
	/// <see cref="Reach"/> either side. Only how high a deer is drawn: where it is stays the herds' pure function (<see cref="Herds"/>),
	/// so this may follow the guard rail as this machine laid it out (on the main thread, once <see cref="GuardRailView"/> has). The
	/// crossings keep the deer off every rail elsewhere, so nothing else comes within reach (meshcheck's deer check). No Unity types.
	/// </summary>
	internal static class DeerHops
	{
		/// <summary>
		/// How high over the ground a deer's hooves are right over a rail, and how far either side of it the bound starts. The guard
		/// rail's beam tops out at 2.55, the K-rail at 2.7 and 0.6 across its top, 2 across its foot: at a unit off the line the hooves
		/// are still 3.7 up. A deer's verge point is 3.5 past the rail's face, so one standing there is on the ground.
		/// </summary>
		internal const double Height = 4.2, Reach = 3.0;

		private const double Cell = 100.0;
		private static Dictionary<long, List<(double ax, double az, double bx, double bz)>> cells;
		private static int piecesSeen = -1;

		/// <summary>How high over the ground a deer at (x, z) is drawn: in the air over a rail, else 0.</summary>
		internal static double Lift(double x, double z)
		{
			double d = Nearest(x, z);
			if (d >= Reach)
			{
				return 0.0;
			}
			double f = d / Reach;
			return Height * (1.0 - f * f);
		}

		/// <summary>How far (x, z) is from the nearest guard rail panel or K-rail line, up to 200.</summary>
		internal static double Nearest(double x, double z)
		{
			Ensure();
			double best = 200.0;
			int cx0 = (int)Math.Floor(x / Cell), cz0 = (int)Math.Floor(z / Cell);
			for (int cx = cx0 - 1; cx <= cx0 + 1; cx++)
			{
				for (int cz = cz0 - 1; cz <= cz0 + 1; cz++)
				{
					if (!cells.TryGetValue(Key(cx, cz), out var list))
					{
						continue;
					}
					foreach (var g in list)
					{
						double dx = g.bx - g.ax, dz = g.bz - g.az, l2 = dx * dx + dz * dz;
						double f = l2 > 1e-9 ? Math.Max(0.0, Math.Min(1.0, ((x - g.ax) * dx + (z - g.az) * dz) / l2)) : 0.0;
						double ex = g.ax + dx * f - x, ez = g.az + dz * f - z;
						best = Math.Min(best, Math.Sqrt(ex * ex + ez * ez));
					}
				}
			}
			return best;
		}

		/// <summary>The rails' segments in a grid, made again once the guard rail has been laid out (its pieces' count changed).</summary>
		private static void Ensure()
		{
			int pieces = GuardRails.Pieces.Count;
			if (cells != null && pieces == piecesSeen)
			{
				return;
			}
			piecesSeen = pieces;
			cells = new Dictionary<long, List<(double, double, double, double)>>();
			foreach (GuardRails.Piece p in GuardRails.Pieces)
			{
				Add(p.Ax, p.Az, p.Bx, p.Bz);
			}
			double beyond = RoadMesh.KRailMid - TrunkLanes.Half;
			foreach (TrunkLanes.Rail r in TrunkLanes.Rails)
			{
				Network.Road road = Network.Roads[r.Road];
				for (int side = -1; side <= 1; side += 2)
				{
					Network.Edge(road, r.S0, side, beyond, out double lx, out double lz, out double _);
					for (double s = r.S0 + 4.0; ; s += 4.0)
					{
						double at = Math.Min(s, r.S1);
						Network.Edge(road, at, side, beyond, out double x, out double z, out double _);
						Add(lx, lz, x, z);
						lx = x;
						lz = z;
						if (at >= r.S1)
						{
							break;
						}
					}
				}
			}
		}

		private static long Key(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

		private static void Add(double ax, double az, double bx, double bz)
		{
			int x0 = (int)Math.Floor(Math.Min(ax, bx) / Cell), x1 = (int)Math.Floor(Math.Max(ax, bx) / Cell);
			int z0 = (int)Math.Floor(Math.Min(az, bz) / Cell), z1 = (int)Math.Floor(Math.Max(az, bz) / Cell);
			for (int cx = x0; cx <= x1; cx++)
			{
				for (int cz = z0; cz <= z1; cz++)
				{
					if (!cells.TryGetValue(Key(cx, cz), out var list))
					{
						cells[Key(cx, cz)] = list = new List<(double, double, double, double)>();
					}
					list.Add((ax, az, bx, bz));
				}
			}
		}
	}
}
