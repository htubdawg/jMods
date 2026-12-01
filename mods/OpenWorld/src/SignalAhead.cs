using System;
using System.Collections.Generic;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// The highway's active Signal Ahead signs (the owner, 2026-12-01, from Pennsylvania's): before each junction with lights on the trunk,
	/// on each trunk way in, a yellow SIGNAL AHEAD diamond hung from a mast arm over the two through lanes, a yellow beacon either side
	/// flashing in turn all the time, and over it a black box whose red RED lights a few seconds before the light ahead turns amber and
	/// stays lit through the amber and red, dark again on green: a driver passing it lit will meet red at the line. Only on the trunk (the
	/// owner: "on the highway only"). Where it stands is fixed with the map and what it shows comes from the light's own plan on the race
	/// clock (<see cref="TrafficSignals.State"/>), so every machine shows the same. <see cref="SignalHeads"/> draws them. No Unity types
	/// (meshcheck's <c>ahead</c> checks them).
	/// </summary>
	internal static class SignalAhead
	{
		/// <summary>One sign, warning the cars coming in along arm <see cref="Arm"/> of junction <see cref="Node"/>.</summary>
		internal sealed class Warn
		{
			public int Node, Arm, Road;
			/// <summary>Where along the trunk it stands, and how far that is short of the junction's middle.</summary>
			public double S, Before;
			/// <summary>The pole's foot (world).</summary>
			public double X, Z;
			/// <summary>The way the arm reaches from the pole over the lanes, and the way the sign faces (back at the cars coming); units.</summary>
			public double Ax, Az, Fx, Fz;
			/// <summary>The road's surface there, from sea level.</summary>
			public double RoadY;
			/// <summary>How far out along the arm the diamond's middle hangs: over the line between the two through lanes.</summary>
			public double SignAt;
		}

		/// <summary>How long before the light ahead turns amber the RED lights (seconds; the owner, 2026-12-01: "just before yellow").</summary>
		internal const double Lead = 3.0;

		/// <summary>
		/// Where it stands: this many seconds short of the junction at the trunk's limit (about 200 m at 55 mph, 160 at 45: where a driver
		/// passing it as it lights stops comfortably, as advance warning flashers are placed); never nearer than <see cref="Nearest"/>.
		/// </summary>
		internal const double Seconds = 8.0, Nearest = 4.5;

		/// <summary>
		/// Clear of the lit junction behind (past its box) and of the road's ends (the wrap's tunnels) by this much; of a side road without
		/// lights joining in between (a street or lane onto the trunk) by <see cref="SideClear"/> past its box (the sign may stand before
		/// it, as real ones do: the drivers it warns are going on to the light).
		/// </summary>
		private const double JunctionClear = 90.0, EndClear = 120.0, SideClear = 30.0;

		/// <summary>No road passing over the trunk within this of the sign (it would hide it, or the arm would hit its deck).</summary>
		private const double OverClear = 60.0;

		/// <summary>
		/// The diamond's half diagonal (a 54 in sign, about 1.4 m a side: a touch over the usual 48 so AHEAD clears its border), the beacons' distance out from its middle; the RED panel set into the diamond's top above SIGNAL (the owner, 2026-12-01: "the RED
		/// goes inside the diamond"): its middle over the diamond's, its half width and half height.
		/// </summary>
		internal const double Half = 3.18, BeaconOut = Half + 1.0, BoxUp = 1.02, BoxHalfW = 0.84, BoxHalfH = 0.34;

		/// <summary>The diamond's bottom corner over the road (17 ft, as the lights' heads).</summary>
		internal const double Clearance = 17.0;

		/// <summary>Every sign, in junction and arm order.</summary>
		internal static readonly List<Warn> All = new List<Warn>();

		/// <summary>Trunk ways into a junction with lights left with no sign (nothing clear along them), for the log and meshcheck.</summary>
		internal static readonly List<(int node, int arm, string why)> Skipped = new List<(int, int, string)>();

		/// <summary>The side roads without lights behind the junction being signed: how far short of it each joins, how far the sign keeps from it.</summary>
		private static readonly List<(double before, double clear)> sides = new List<(double, double)>();

		/// <summary>Why the spots tried for the sign being placed were not clear (for <see cref="Skipped"/>).</summary>
		private static int onBridge, notClear, underRoad;

		/// <summary>Whether the RED of the sign before arm <paramref name="arm"/> of <paramref name="node"/> is lit at race clock <paramref name="t"/>: the through heads amber or red, or turning amber within <see cref="Lead"/>.</summary>
		internal static bool Red(int node, int arm, double t)
		{
			return TrafficSignals.State(node, arm, -1, t) != TrafficSignals.Green || TrafficSignals.State(node, arm, -1, t + Lead) != TrafficSignals.Green;
		}

		/// <summary>Which beacon is lit at race clock <paramref name="t"/>: 0 the left (as the drivers see it), 1 the right; each half a second in turn, always.</summary>
		internal static int Beacon(double t)
		{
			return t - Math.Floor(t) < 0.5 ? 0 : 1;
		}

		/// <summary>The ways in that get a sign: each trunk arm of a junction with lights whose main line is the trunk.</summary>
		internal static bool Wanted(int node, int arm)
		{
			if (!TrafficSignals.TrunkArrows(node))
			{
				return false;
			}
			return Network.Roads[Traffic.Edges[Traffic.Links[node][arm]].Road].Kind == RoadKind.Trunk;
		}

		/// <summary>Lays out the signs (after <see cref="SignalPoles.Build"/>, whose poles they keep clear of).</summary>
		internal static void Build()
		{
			Junctions.Ensure();
			All.Clear();
			Skipped.Clear();
			foreach (int node in TrafficSignals.Nodes)
			{
				for (int k = 0; k < Traffic.Links[node].Count; k++)
				{
					if (!Wanted(node, k))
					{
						continue;
					}
					onBridge = notClear = underRoad = 0;
					Warn w = Place(node, k, out double room);
					if (w != null)
					{
						All.Add(w);
					}
					else
					{
						Skipped.Add((node, k, room < 0.0 ? "no room" : "room " + (room / 3.3).ToString("0") + " m real, spots on a bridge " + onBridge + ", not clear " + notClear + ", under a road " + underRoad));
					}
				}
			}
		}

		/// <summary>
		/// The sign for the way in along arm <paramref name="k"/> of <paramref name="node"/>: back along the trunk from the junction
		/// <see cref="Seconds"/> at the limit, else the nearest clear spot further out (a little) or in (to <see cref="Nearest"/>), short of
		/// the lit junction behind and clear of the side roads between; null if none is clear (<paramref name="room"/> -1: no room at all).
		/// </summary>
		private static Warn Place(int node, int k, out double room)
		{
			Traffic.Edge e = Traffic.Edges[Traffic.Links[node][k]];
			Network.Road road = Network.Roads[e.Road];
			// Coming in the way the distance grows when the junction is the edge's B end.
			int dir = e.B == node ? 1 : -1;
			double js = e.B == node ? e.Sb : e.Sa;
			Traffic.At(road, js, out double nx, out double nz, out double _);
			double limit = Traffic.Limit(RoadKind.Trunk, nx, nz);
			double want = limit * Seconds, least = limit * Nearest;
			// The furthest out it may go: short of the lit junction behind and the road's ends; the side roads between noted.
			room = dir > 0 ? js - EndClear : road.S[road.Count - 1] - EndClear - js;
			sides.Clear();
			foreach (int edge in Traffic.RoadEdges[e.Road])
			{
				Traffic.Edge o = Traffic.Edges[edge];
				foreach ((int at, double os) in new[] { (o.A, o.Sa), (o.B, o.Sb) })
				{
					double before = (js - os) * dir;
					if (at == node || before <= 0.0)
					{
						continue;
					}
					if (TrafficSignals.Has(at))
					{
						room = Math.Min(room, before - Traffic.Nodes[at].Box - JunctionClear);
					}
					else
					{
						sides.Add((before, Traffic.Nodes[at].Box + SideClear));
					}
				}
			}
			if (room < least)
			{
				room = -1.0;
				return null;
			}
			// Tried in order: the wanted spot, then by tens a little further out, then nearer in to the least.
			List<double> tries = new List<double>();
			for (double d = 0.0; d <= 60.0; d += 10.0)
			{
				tries.Add(want + d);
			}
			for (double d = want - 10.0; d >= least; d -= 10.0)
			{
				tries.Add(d);
			}
			foreach (double before in tries)
			{
				if (before > room || sides.Exists(sd => Math.Abs(sd.before - before) < sd.clear))
				{
					continue;
				}
				Warn w = Try(node, k, e.Road, js - dir * before, dir, before);
				if (w != null)
				{
					return w;
				}
			}
			return null;
		}

		/// <summary>The sign at <paramref name="s"/> along trunk road <paramref name="r"/> for cars going <paramref name="dir"/>, or null where it isn't clear.</summary>
		private static Warn Try(int node, int k, int r, double s, int dir, double before)
		{
			Network.Road road = Network.Roads[r];
			Network.Locate(road, s, out int i, out double _);
			// Not on a bridge (the pole would stand in the air), nor on a bay's widening.
			for (int j = Math.Max(0, i - 2); j <= Math.Min(road.Count - 1, i + 3); j++)
			{
				if (road.Bridge[j])
				{
					onBridge++;
					return null;
				}
			}
			Traffic.At(road, s - 2.0, out double ax, out double az, out double _);
			Traffic.At(road, s + 2.0, out double bx, out double bz, out double _);
			Traffic.At(road, s, out double cx, out double cz, out double cy);
			double tx = bx - ax, tz = bz - az, tl = Math.Sqrt(tx * tx + tz * tz);
			if (tl < 1e-6)
			{
				return null;
			}
			// The cars' way (h) and their right (rx, rz): x right, z forward seen from above, as SignalPoles.
			double hx = tx / tl * dir, hz = tz / tl * dir, rx = hz, rz = -hx;
			double side = Network.Widened(road, s) + SignalPoles.PoleOut;
			foreach (double out_ in new[] { 0.0, 2.5, 5.0 })
			{
				double px = cx + rx * (side + out_), pz = cz + rz * (side + out_);
				if (Overhead(r, cx, cz))
				{
					underRoad++;
					return null;
				}
				if (!SignalPoles.Clear(px, pz) || NearPole(px, pz))
				{
					notClear++;
					continue;
				}
				return new Warn
				{
					Node = node,
					Arm = k,
					Road = r,
					S = s,
					Before = before,
					X = px,
					Z = pz,
					Ax = -rx,
					Az = -rz,
					Fx = -hx,
					Fz = -hz,
					RoadY = cy,
					// Over the dashed line between the through lanes: halfway between the two lanes' middles.
					SignAt = side + out_ - (TrunkLanes.InnerMid + TrunkLanes.OuterMid) * 0.5,
				};
			}
			return null;
		}

		/// <summary>Whether a traffic light's pole or another sign's stands within 6 of (x, z).</summary>
		private static bool NearPole(double x, double z)
		{
			foreach (SignalPoles.Mast m in SignalPoles.All)
			{
				if ((m.X - x) * (m.X - x) + (m.Z - z) * (m.Z - z) < 36.0 || (m.Span > 0.0 && (m.X2 - x) * (m.X2 - x) + (m.Z2 - z) * (m.Z2 - z) < 36.0))
				{
					return true;
				}
			}
			foreach (Warn w in All)
			{
				if ((w.X - x) * (w.X - x) + (w.Z - z) * (w.Z - z) < 36.0)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Whether a road other than trunk road <paramref name="own"/> passes within <see cref="OverClear"/> (plus its half width) of (x, z): over it on a bridge, or under it.</summary>
		internal static bool Overhead(int own, double x, double z)
		{
			for (int r = 0; r < Network.Roads.Count; r++)
			{
				Network.Road road = Network.Roads[r];
				if (r == own || road.Count < 2 || road.Kind == RoadKind.Trunk)
				{
					continue;
				}
				double reach = OverClear + road.Half;
				for (int i = 0; i + 1 < road.Count; i++)
				{
					if (Math.Abs(road.X[i] - x) > reach + 60.0 || Math.Abs(road.Z[i] - z) > reach + 60.0)
					{
						continue;
					}
					if (!road.Bridge[i] && !road.Bridge[i + 1])
					{
						continue;
					}
					Lines.Project(road.X, road.Z, i, x, z, out double _, out double d);
					if (d < reach)
					{
						return true;
					}
				}
			}
			return false;
		}
	}
}
