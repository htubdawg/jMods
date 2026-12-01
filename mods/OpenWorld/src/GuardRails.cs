using System;
using System.Collections.Generic;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// The highway's W-beam guard rail, laid out once from the layout (pure, deterministic, no Unity types; <see cref="GuardRailView"/>
	/// draws them and breaks them). On the trunk's outer edges only (the owner, 2026-12-01: "breakable guard rails to the highway
	/// only"), and only where a real highway would have them (the Roadside Design Guide's warrants, rural divided highway): over a high
	/// fill, where water comes near the road, where woods, a rock cut or a sign's pole stand within the clear zone (about 9 m from the
	/// edge: the rail shields them), and on the approaches to a bridge, the rail running up to the parapet. A run is carried
	/// on past what needs it (further upstream, where its traffic comes from), ends turned down into the ground, and is kept out of the
	/// side roads' mouths, off other roads, the water, the signs' and the lights' poles, the bridges' decks and the tunnels.
	/// The rail stands just off the paving on the flat verge: its face <see cref="Face"/> past the edge, the posts behind it.
	/// </summary>
	internal static class GuardRails
	{
		/// <summary>A run of rail on trunk road <see cref="Road"/>'s edge <see cref="Side"/> (+1 left of the way its distance grows), from <see cref="S0"/> to <see cref="S1"/>, ends included.</summary>
		internal struct Run
		{
			public int Road, Side;
			public double S0, S1;
		}

		/// <summary>
		/// One breakable piece: a panel with its posts, from <see cref="A"/> to <see cref="B"/> along the rail's face (world, heights the
		/// road edge's from sea level). A run's first and last are its ends (<see cref="EndA"/>, <see cref="EndB"/>: the beam turned down
		/// into the ground over the piece). (<see cref="Nx"/>, <see cref="Nz"/>) points from the rail to the road.
		/// </summary>
		internal struct Piece
		{
			public int Run;
			public double Ax, Az, Ay, Bx, Bz, By, Nx, Nz;
			public bool EndA, EndB;
		}

		internal static readonly List<Run> Runs = new List<Run>();
		internal static readonly List<Piece> Pieces = new List<Piece>();

		/// <summary>The rail's face this far past the paving's edge (about 0.5 m: on the flat verge, before the bank).</summary>
		internal const double Face = 1.5;
		/// <summary>A W-beam panel's length between splices: 12 ft 6 in.</summary>
		internal const double Panel = 12.6;
		/// <summary>The samples along each edge.</summary>
		private const double Step = 6.0;
		/// <summary>A fill this high under the road edge (units, about 1.7 m), measured past the flat shoulder, warrants rail: the trunk's banks are steep (its bed shaped into the land within a few metres), and over a steep bank a fill this low is warranted on a high-speed road.</summary>
		internal const double Drop = 5.5;
		/// <summary>Where the fill is measured, past the paving's edge: past the shoulder, and further down the bank.</summary>
		private const double DropNear = 16.0, DropFar = 30.0, DropFarWarrant = 10.0;
		/// <summary>Water this near the road (past the edge) warrants rail.</summary>
		private const double WaterNear = 30.0;
		/// <summary>The clear zone past the edge: woods, rock or a pole nearer than this warrant rail (30 ft for a rural high-speed road).</summary>
		private const double ClearZone = 30.0;
		/// <summary>Woods this near the edge warrant rail: the trees just past the verge (they stand from about 6 off it), not every wood in the clear zone, or most of the highway would be railed.</summary>
		private const double WoodsNear = 8.0;
		/// <summary>How far each side of a bridge's deck its approaches are railed.</summary>
		private const double Approach = 90.0;
		/// <summary>How far a run is carried on past what needs it, upstream (traffic coming) and downstream.</summary>
		private const double LeadIn = 60.0, LeadOut = 20.0;
		/// <summary>Runs this close are joined; a run shorter than this is dropped (a stub of rail protects nothing).</summary>
		private const double Join = 60.0, Shortest = 60.0;
		/// <summary>No rail this near a trunk road's ends (the tunnels).</summary>
		private const double EndClear = 150.0;
		/// <summary>Nor this near a side road's middle on its side: the mouth and its corners.</summary>
		private const double MouthClear = TrunkLanes.Mouth + 25.0;

		/// <summary>Lays the rail out. After <see cref="SignalPoles.Build"/> and <see cref="SignalAhead.Build"/> (whose poles it keeps clear of).</summary>
		internal static void Build()
		{
			Runs.Clear();
			Pieces.Clear();
			for (int t = 0; t < Network.Roads.Count; t++)
			{
				Network.Road trunk = Network.Roads[t];
				if (trunk.Kind != RoadKind.Trunk || trunk.Count < 2)
				{
					continue;
				}
				for (int side = -1; side <= 1; side += 2)
				{
					Edge(t, side);
				}
			}
			for (int r = 0; r < Runs.Count; r++)
			{
				Cut(r);
			}
		}

		/// <summary>The runs along one edge of trunk road <paramref name="t"/>.</summary>
		private static void Edge(int t, int side)
		{
			Network.Road road = Network.Roads[t];
			double length = road.S[road.Count - 1];
			int n = (int)Math.Floor(length / Step) + 1;
			bool[] want = new bool[n], blocked = new bool[n];
			for (int k = 0; k < n; k++)
			{
				double s = Math.Min(length, k * Step);
				blocked[k] = Blocked(t, side, s, length);
				want[k] = !blocked[k] && Warrant(t, side, s);
			}
			// The traffic beside this edge goes the way the distance grows on the right edge (right-hand traffic), so upstream is back.
			int up = side < 0 ? -1 : 1;
			int lead = (int)Math.Round(LeadIn / Step), trail = (int)Math.Round(LeadOut / Step);
			bool[] grown = (bool[])want.Clone();
			for (int k = 0; k < n; k++)
			{
				if (!want[k])
				{
					continue;
				}
				// Carried on each way until blocked.
				for (int d = 1; d <= lead; d++)
				{
					int j = k - up * d;
					if (j < 0 || j >= n || blocked[j])
					{
						break;
					}
					grown[j] = true;
				}
				for (int d = 1; d <= trail; d++)
				{
					int j = k + up * d;
					if (j < 0 || j >= n || blocked[j])
					{
						break;
					}
					grown[j] = true;
				}
			}
			// Short gaps with nothing in them filled.
			int gapMax = (int)Math.Round(Join / Step);
			for (int k = 0; k < n; k++)
			{
				if (grown[k] || k == 0)
				{
					continue;
				}
				int e = k;
				while (e < n && !grown[e] && !blocked[e])
				{
					e++;
				}
				if (grown[k - 1] && e < n && grown[e] && e - k <= gapMax)
				{
					for (int j = k; j < e; j++)
					{
						grown[j] = true;
					}
				}
				k = e;
			}
			for (int k = 0; k < n; k++)
			{
				if (!grown[k])
				{
					continue;
				}
				int e = k;
				while (e + 1 < n && grown[e + 1])
				{
					e++;
				}
				// Half a step short of the samples either side that aren't railed, so a blocked sample is never inside the rail.
				double s0 = Math.Max(0.0, k * Step), s1 = Math.Min(length, e * Step);
				if (s1 - s0 >= Shortest)
				{
					Runs.Add(new Run { Road = t, Side = side, S0 = s0, S1 = s1 });
				}
				k = e;
			}
		}

		/// <summary>Whether rail is wanted on edge <paramref name="side"/> of road <paramref name="t"/> at <paramref name="s"/>: a high fill, water near, or a bridge's approach.</summary>
		private static bool Warrant(int t, int side, double s)
		{
			Network.Road road = Network.Roads[t];
			Network.Edge(road, s, side, 0.0, out double ex, out double ez, out double ey);
			double top = ey + Network.Lift;
			Network.Edge(road, s, side, DropNear, out double nx, out double nz, out double _);
			Network.Edge(road, s, side, DropFar, out double fx, out double fz, out double _);
			if (top - WorldGen.Height(nx, nz) > Drop || top - WorldGen.Height(fx, fz) > DropFarWarrant)
			{
				return true;
			}
			foreach (double out_ in new[] { 6.0, WaterNear * 0.5, WaterNear })
			{
				Network.Edge(road, s, side, out_, out double wx, out double wz, out double _);
				if (Rivers.Water(wx, wz, out double level) && WorldGen.Height(wx, wz) - Network.Lift < level + 0.3)
				{
					return true;
				}
			}
			foreach (double out_ in new[] { WoodsNear })
			{
				Network.Edge(road, s, side, out_, out double cx, out double cz, out double _);
				Cover cover = Herds.CoverAt(cx, cz);
				if (cover == Cover.Forest)
				{
					return true;
				}
			}
			Network.Edge(road, s, side, ClearZone * 0.5, out double px, out double pz, out double _);
			if (NearPole(px, pz, ClearZone * 0.5))
			{
				return true;
			}
			Network.Locate(road, s, out int i, out double _);
			int reach = (int)Math.Ceiling(Approach / Network.Step);
			for (int j = Math.Max(0, i - reach); j <= Math.Min(road.Count - 1, i + reach + 1); j++)
			{
				if (road.Bridge[j] && Math.Abs(road.S[j] - s) <= Approach)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Whether no rail may stand on edge <paramref name="side"/> of road <paramref name="t"/> at <paramref name="s"/>.</summary>
		internal static bool Blocked(int t, int side, double s, double length)
		{
			if (s < EndClear || s > length - EndClear)
			{
				return true;
			}
			Network.Road road = Network.Roads[t];
			Network.Locate(road, s, out int i, out double _);
			if (road.Bridge[i] || road.Bridge[Math.Min(road.Count - 1, i + 1)])
			{
				return true;
			}
			foreach (TrunkLanes.Junction j in TrunkLanes.Junctions)
			{
				if (j.Road == t && (j.Side == 0 || j.Side == side) && Math.Abs(j.S - s) < MouthClear)
				{
					return true;
				}
			}
			foreach (double out_ in new[] { Face, Face + 1.0 })
			{
				Network.Edge(road, s, side, out_, out double x, out double z, out double _);
				if (Network.NearOther(x, z, t, 3.0) || Network.OnOtherPaving(x, z, t))
				{
					return true;
				}
				if (Rivers.Water(x, z, out double level) && WorldGen.Height(x, z) - Network.Lift < level + 0.3)
				{
					return true;
				}
				if (Signs.Near(x, z, 3.0) || NearPole(x, z, 1.2))
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Whether a traffic light's pole or a Signal Ahead sign's stands within <paramref name="r"/> of (x, z).</summary>
		private static bool NearPole(double x, double z, double r)
		{
			double r2 = r * r;
			foreach (SignalPoles.Mast m in SignalPoles.All)
			{
				if ((m.X - x) * (m.X - x) + (m.Z - z) * (m.Z - z) < r2 || (m.Span > 0.0 && (m.X2 - x) * (m.X2 - x) + (m.Z2 - z) * (m.Z2 - z) < r2))
				{
					return true;
				}
			}
			foreach (SignalAhead.Warn w in SignalAhead.All)
			{
				if ((w.X - x) * (w.X - x) + (w.Z - z) * (w.Z - z) < r2)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Run <paramref name="r"/> cut into panels of about <see cref="Panel"/>, the first and last its turned-down ends.</summary>
		private static void Cut(int r)
		{
			Run run = Runs[r];
			Network.Road road = Network.Roads[run.Road];
			int n = Math.Max(3, (int)Math.Round((run.S1 - run.S0) / Panel));
			double len = (run.S1 - run.S0) / n;
			for (int k = 0; k < n; k++)
			{
				double sa = run.S0 + len * k, sb = run.S0 + len * (k + 1);
				Network.Edge(road, sa, run.Side, Face, out double ax, out double az, out double _);
				Network.Edge(road, sb, run.Side, Face, out double bx, out double bz, out double _);
				Network.Edge(road, sa, run.Side, 0.0, out double ix, out double iz, out double ay);
				Network.Edge(road, sb, run.Side, 0.0, out double jx, out double jz, out double by);
				double nx = (ix - ax) + (jx - bx), nz = (iz - az) + (jz - bz), nl = Math.Sqrt(nx * nx + nz * nz);
				Pieces.Add(new Piece
				{
					Run = r,
					Ax = ax, Az = az, Ay = ay,
					Bx = bx, Bz = bz, By = by,
					Nx = nl > 1e-9 ? nx / nl : 0.0,
					Nz = nl > 1e-9 ? nz / nl : 0.0,
					EndA = k == 0,
					EndB = k == n - 1,
				});
			}
		}

		/// <summary>How much rail there is (units).</summary>
		internal static double Length()
		{
			double total = 0.0;
			foreach (Run r in Runs)
			{
				total += r.S1 - r.S0;
			}
			return total;
		}
	}
}
