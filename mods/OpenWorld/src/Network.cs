using System;
using System.Collections.Generic;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// Road classes, biggest first. A road may follow a road of its own class or bigger, never a smaller one. The courses' roads come
	/// last: no road follows them.
	/// </summary>
	internal enum RoadKind
	{
		Trunk = 0,
		Primary = 1,
		Secondary = 2,
		Street = 3,
		Lane = 4,
		/// <summary>
		/// A gravel drive from a back road to a farm or a house, with a mailbox at its mouth (<see cref="Network.Drives"/>): short, a
		/// car's width and a bit, unpaved like a track. Smaller than a lane, so no lane ends on one; it ends in a yard, the one dead end
		/// the country is full of.
		/// </summary>
		Drive = 5,
		Track = 6,
		/// <summary>A gravel footpath, out from the dead ends of streets into the country. Unpaved like a track, and narrower.</summary>
		Path = 7,
		/// <summary>
		/// The rally stage (<see cref="Rally"/>): a closed loop of gravel road through the upland woods, unpaved like a track and wider.
		/// Smallest of all, so no road follows it; none comes near it either (its ground is closed to the router).
		/// </summary>
		Rally = 8,
		/// <summary>
		/// The hill climb (<see cref="HillClimb"/>): a narrow tarmac road from a valley floor up to a col, paved like a lane. Not in the
		/// network: no road joins or crosses it (its ground is closed to the router) but the lane at its foot, which meets it end to end.
		/// </summary>
		Climb = 9,
	}

	/// <summary>
	/// The roads, laid out the way real road networks come about, in order of importance:
	///
	///   1. a dual-carriageway trunk road crossing the region from the west edge to the east, bypassing the towns, with each town
	///      joined to it;
	///   2. main roads between towns and villages: the Gabriel graph of the places (two places are neighbours if no other place is in
	///      the circle between them, which matches real road links far better than a tree), taken in order of "gravity" (population
	///      times population over distance squared), the strongest links as primary roads, the rest secondary, and a road over the
	///      mountains to the north edge;
	///   3. streets grown out from the roads in each town and village (<see cref="Grow"/>);
	///   4. a lane from every hamlet and farm to the nearest road, and some between neighbouring hamlets;
	///   5. farm tracks branching off the lanes and minor roads.
	///
	/// Every road is routed with A* over the land on a 100-unit grid (<see cref="Router"/>), costed by grade (each class has its own
	/// limit), with bridges dear and water closed. Following a road already built (of the same class or bigger) is cheap, so a new
	/// road shares the way with the network and only the new part is built: it leaves and joins the network at junctions. Then it is
	/// smoothed into curves, given a height profile held to its class's grade that meets the roads it joins and crosses at their height,
	/// and lifted onto bridges over rivers. The ground is then cut and filled to every road's bed (<see cref="Ground"/>).
	///
	/// Built once, with <see cref="Rng"/> and plain arithmetic only, so every player gets the same roads, and never changed afterwards,
	/// so the worker threads that build tiles can read it freely.
	/// </summary>
	internal static partial class Network
	{
		internal sealed class Road
		{
			public RoadKind Kind;
			public string Name;
			/// <summary>Half the paved width.</summary>
			public double Half;
			public double[] X;
			public double[] Z;
			/// <summary>Height of the road line, from sea level (add <see cref="Lift"/> for the scene).</summary>
			public double[] Y;
			/// <summary>Distance along the road at each sample, for the texture.</summary>
			public double[] S;
			/// <summary>True where the road is on a bridge: the ground under it is left as it is.</summary>
			public bool[] Bridge;
			/// <summary>
			/// True where the bridge's deck is over the water: held at its height, clear of the water. The rest of a deck (out over the
			/// banks) may ramp down at the road's grade, so a junction just past a bridge can be reached.
			/// </summary>
			public bool[] Over;
			/// <summary>The stretches not drawn because they lie on a road drawn over them (<see cref="Junctions"/>), in order.</summary>
			public List<Gap> Gaps = new List<Gap>();
			/// <summary>Per sample: the surface's cross-fall (rise per unit to the left), in a mouth, so it meets the other road flush.</summary>
			public double[] Tilt;
			/// <summary>Per piece (sample i to i + 1): the fractions of it drawn, from the first to the last (a piece a cut runs into is part drawn).</summary>
			public double[] From;
			public double[] To;
			/// <summary>Per sample: brought to meet the surface of a road drawn over it, by a cut (<see cref="Level"/>), so held there by <see cref="Regrade"/>.</summary>
			public bool[] Met;
			/// <summary>Per sample: near a bridge, so the bank built for it never fills the river's channel.</summary>
			public bool[] Abut;
			/// <summary>A closed loop (the rally stage): its last sample is its first, and its sides are taken round the join.</summary>
			public bool Loop;
			/// <summary>
			/// Where the road's start (0) or end (1) meets another road's end, carrying straight on (<see cref="Joints"/>): the side
			/// both take there, across the bend between them, so the two ribbons meet edge to edge; and the half width it widens to
			/// there (0: its own), the other's.
			/// </summary>
			public bool Joined0, Joined1;
			public double Side0X, Side0Z, Side1X, Side1Z;
			public double Taper0, Taper1;
			/// <summary>The road's start (0) or end (1) is a dead end: no road there, so the road is rounded off into the ground (<see cref="DeadEnds"/>).</summary>
			public bool Dead0, Dead1;
			/// <summary>
			/// The road widened by <see cref="Wide"/> (a lane, for a left-turn bay in its middle: <see cref="TurnBays"/>) from
			/// <see cref="WideA1"/> to <see cref="WideB0"/> along it, tapering in from <see cref="WideA0"/> and out to <see cref="WideB1"/>
			/// past <see cref="WideB0"/>; 0 for none (every other road).
			/// </summary>
			public double Wide, WideA0, WideA1, WideB0, WideB1;
			public int Count => X.Length;
		}

		/// <summary>What each class is like: width, steepest grade, how much it smooths the land, how it curves.</summary>
		private struct Class
		{
			public double Half;
			public double Grade;
			public int Window;
			public int Keep;
			public int Rounds;
			public double Soft;
			public double Steep;
			public double Bank;
		}

		private static readonly Class[] Classes =
		{
			// Half widths: a lane is 11 units (a car is about 5.4 wide). Trunk: two carriageways of two lanes either side of a grass
			// median 24 wide (left-turn bays cut into it at the junctions), a paved shoulder of 4 outside each (TrunkLanes). 66 across
			// until 0.34.0; then a median of 10 and shoulders a lane wide for the junctions' deceleration and acceleration lanes.
			new Class { Half = TrunkLanes.Half, Grade = 0.05, Window = 40, Keep = 6, Rounds = 4, Soft = 0.035, Steep = 8.0, Bank = 160.0 },
			new Class { Half = 14.0, Grade = 0.07, Window = 22, Keep = 4, Rounds = 3, Soft = 0.05, Steep = 5.0, Bank = 120.0 },
			new Class { Half = 12.0, Grade = 0.09, Window = 14, Keep = 3, Rounds = 3, Soft = 0.07, Steep = 3.0, Bank = 90.0 },
			new Class { Half = 10.0, Grade = 0.11, Window = 3, Keep = 1, Rounds = 2, Soft = 0.09, Steep = 2.0, Bank = 30.0 },
			new Class { Half = 7.5, Grade = 0.11, Window = 6, Keep = 2, Rounds = 3, Soft = 0.09, Steep = 2.0, Bank = 40.0 },
			// A drive 3 m wide.
			new Class { Half = 5.0, Grade = 0.14, Window = 3, Keep = 1, Rounds = 2, Soft = 0.12, Steep = 1.5, Bank = 20.0 },
			new Class { Half = 5.0, Grade = 0.14, Window = 3, Keep = 1, Rounds = 2, Soft = 0.12, Steep = 1.5, Bank = 25.0 },
			// A footpath 1.5 m wide.
			new Class { Half = 2.5, Grade = 0.18, Window = 3, Keep = 1, Rounds = 2, Soft = 0.15, Steep = 1.5, Bank = 15.0 },
			// The rally stage, 5 m wide: routed by Rally itself, so only its grade, window and bank are used.
			new Class { Half = Rally.Half, Grade = 0.12, Window = 4, Keep = 2, Rounds = 3, Soft = 0.10, Steep = 3.0, Bank = 30.0 },
			// The hill climb, a lane's width: routed by HillClimb itself, so only its grade, window and bank are used; its banks are
			// wide, as it is cut into the mountainside up to 10 m.
			new Class { Half = HillClimb.Half, Grade = HillClimb.Grade, Window = 3, Keep = 1, Rounds = 2, Soft = 0.10, Steep = 1.2, Bank = 60.0 },
		};

		internal static double HalfOf(RoadKind kind)
		{
			return Classes[(int)kind].Half;
		}

		/// <summary>
		/// Drives, farm tracks, footpaths and the rally stage: no paving, verge, junction cuts or bridges; a ribbon on a shallow bed
		/// pressed into the ground. (The hill climb, after them, is paved.)
		/// </summary>
		internal static bool Unpaved(RoadKind kind)
		{
			return kind >= RoadKind.Drive && kind <= RoadKind.Rally;
		}

		/// <summary>The soft edge each side of a track's or path's ribbon, from the ribbon down to the ground.</summary>
		internal static double EdgeOf(RoadKind kind)
		{
			return kind == RoadKind.Path || kind == RoadKind.Drive ? 1.5 : kind == RoadKind.Rally ? 2.5 : 2.0;
		}

		/// <summary>
		/// How far past a track's or path's soft edges its bed stays flat: further than the ground's 5-unit triangles reach, so none of
		/// them rises into the ribbon from the bank beyond.
		/// </summary>
		internal const double UnpavedFlat = 3.0;

		/// <summary>A track's or path's ribbon lies this far over its bed (which is <see cref="TrackDepth"/> under its line).</summary>
		internal const double UnpavedLift = 0.15;

		/// <summary>Distance between a road's samples.</summary>
		internal const double Step = 8.0;

		/// <summary>Flat ground either side of the paving before the bank starts.</summary>
		internal const double Shoulder = 4.0;

		/// <summary>The road bed is this far under the road surface, so the ground never shows through the paving.</summary>
		internal const double BedDepth = 0.5;

		/// <summary>The ground is pressed this far into a shallow bed along a farm track or footpath, with soft edges; its ribbon lies on it.</summary>
		internal const double TrackDepth = 0.3;

		/// <summary>The gravel verge each side of a paved road, from its edge down to the ground, as wide as the flat shoulder it lies on.</summary>
		internal const double Verge = Shoulder;

		/// <summary>A bridge's deck runs this far past the water each side, so its ends stand on the banks.</summary>
		private const double Abutment = 6.0;

		/// <summary>Clearance of a bridge's deck over the water, before the allowance for a wide road.</summary>
		private const double DeckClear = 5.0;

		/// <summary>How far the mouth of a road that ends on another flares out (each side, at most) and over what length of road.</summary>
		private const double Flare = 4.0;
		private const double FlareLength = 14.0;

		/// <summary>Over what length a track's or path's ribbon narrows into the ground at a dead end (<see cref="Fade"/>).</summary>
		private const double DeadTaper = 16.0;

		/// <summary>Over what length a road that carries on into a wider one widens to it (<see cref="Joints"/>).</summary>
		private const double TaperLength = 24.0;

		/// <summary>Over what length a road's height is eased to meet the road it carries on into, at their joint.</summary>
		private const double JointEase = 24.0;

		/// <summary>
		/// The sharpest bend between two roads that meet end to end and are drawn as one road carrying on round it: 75 degrees, as its
		/// cosine (a constant, so no <c>Math.Cos</c> in the layout).
		/// </summary>
		private const double JointTurn = 0.25881904510252074;

		/// <summary>
		/// The sharpest bend for two roads that are the only ones ending at a place: 125 degrees, as its cosine (Harrow's corner turns 101, Farm 62's yard 120.5). Two town streets meeting
		/// end to end at about a right angle (an L) were neither a joint nor a hub (three roads or more), so each was cut square for the other
		/// and the outside of the corner was ground (Harrow, the worst hole in meshcheck's holes); drawn as one road round the bend the
		/// corner is paved, mitred.
		/// </summary>
		private const double CornerTurn = -0.573576436351046;

		/// <summary>Length of the apron round a cut, over which the road is brought to meet the other road's surface.</summary>
		private const double Apron = 16.0;

		/// <summary>Where a road meets another at a cut, its surface is this far under the other's: never through it, and no lip to feel.</summary>
		private const double MouthDrop = 0.05;

		/// <summary>
		/// How far each class's surface is drawn above its road line: bigger roads higher, so where two surfaces overlap the bigger road
		/// is cleanly on top (as its markings would be); small enough to drive over. A track's or path's ribbon is under its line, on its
		/// pressed bed, so where it meets a road it is under that road's surface and needs no cut; a path's a little under a track's, so
		/// where one ends on the other they do not flicker; a drive's a little under a track's too.
		/// </summary>
		private static readonly double[] Tops = { 0.20, 0.16, 0.12, 0.08, 0.05, UnpavedLift - TrackDepth - 0.01, UnpavedLift - TrackDepth, UnpavedLift - TrackDepth - 0.02, UnpavedLift - TrackDepth, 0.05 };

		/// <summary>How far a road of this class is drawn above its road line (see <see cref="Tops"/>).</summary>
		internal static double Top(RoadKind kind)
		{
			return Tops[(int)kind];
		}

		internal static readonly List<Road> Roads = new List<Road>();

		/// <summary>The circuit's road, from its paddock gate to the network (null if there is no circuit).</summary>
		internal static Road CircuitRoad;

		/// <summary>The rally stage's track, from the back of its service area to the network (null if there is no stage).</summary>
		internal static Road RallyAccess;

		/// <summary>The hill climb's lane, from its foot to the network (null if there is no hill climb).</summary>
		internal static Road ClimbAccess;

		/// <summary>Where roads leave the world: the mouth of a tunnel into the edge wall, facing out along (DirX, DirZ).</summary>
		internal struct Portal
		{
			public double X;
			public double Z;
			public double Y;
			public double DirX;
			public double DirZ;
			public double Half;
			/// <summary>The road that leaves here (its index in <see cref="Roads"/>): the trunk leaves at both ends, and <see cref="Wrap"/> joins them.</summary>
			public int Road;
		}

		internal static readonly List<Portal> Portals = new List<Portal>();

		/// <summary>
		/// Where the player starts: on the main town's road in, just outside the town, facing its middle (or, if the town has no such
		/// road, on the trunk road near it).
		/// </summary>
		internal static double SpawnX;
		internal static double SpawnZ;
		internal static double SpawnY;
		internal static double SpawnDirX = 1.0;
		internal static double SpawnDirZ;

		/// <summary>Sideways offset (to the right of the way the grid faces) of the second car of each pair on the grid: the other lane.</summary>
		internal static double SpawnPair = 11.0;

		/// <summary>
		/// Added to every height for the scene, so the road at the spawn is at 0.5: the Multiplayer mod puts every car at height 1 on
		/// the grid (its own grid rule), which is then just resting on the road.
		/// </summary>
		internal static double Lift;

		/// <summary>Milliseconds the layout took, for the log.</summary>
		internal static double BuildMs;

		private static readonly object gate = new object();
		private static volatile bool built;

		/// <summary>Builds the world's layout if it has not been built yet. Safe from any thread; the first call does the work.</summary>
		internal static void Ensure()
		{
			if (built)
			{
				return;
			}
			lock (gate)
			{
				if (!built)
				{
					System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
					Build();
					Wrap.Find();
					TrunkLanes.Build();
					BuildMs = watch.Elapsed.TotalMilliseconds;
					built = true;
				}
			}
		}

		private static Router router;
		private static Segments segments;

		private static void Build()
		{
			Rivers.Build();
			Rng rng = new Rng(Noise.Mix(WorldGen.Seed ^ 0x5157_E5UL));
			Places.Build(rng);
			segments = new Segments();
			router = new Router();
			Reserved.Clear();
			Rects.Clear();
			Markets.Clear();
			RallyAccess = null;
			ClimbAccess = null;

			// 0. The rally stage and the hill climb, before any other road: they all go round them.
			if (Rally.Exists)
			{
				AddRally();
			}
			if (HillClimb.Exists)
			{
				AddClimb();
			}

			List<Places.Place> towns = Places.All.FindAll(p => p.Kind == PlaceKind.Town);
			List<Places.Place> villages = Places.All.FindAll(p => p.Kind == PlaceKind.Village);
			List<Places.Place> hamlets = Places.All.FindAll(p => p.Kind == PlaceKind.Hamlet);

			// 1. The trunk road, west edge to east edge, then each town joined to it.
			Gate(true, out double wx, out double wz);
			Gate(false, out double ex, out double ez);
			Road trunk = null;
			foreach (Road r in Route(RoadKind.Trunk, "Trunk road", wx, wz, ex, ez, false))
			{
				trunk = trunk == null || r.Count > trunk.Count ? r : trunk;
			}
			if (trunk != null)
			{
				trunk = Extend(trunk, true);
				trunk = Extend(trunk, false);
				Spawn(trunk, towns.Count > 0 ? towns[0] : null);
				Round(trunk);
			}
			bool onLink = false;
			for (int t = 0; t < towns.Count; t++)
			{
				List<Road> link = RouteToNetwork(RoadKind.Primary, towns[t].Name + " link", towns[t].X, towns[t].Z, RoadKind.Trunk);
				// The spawn: on the main town's road in, just outside the town, facing its middle (levelled now, before anything joins it).
				if (t == 0 && link.Count > 0)
				{
					SpawnOnLink(link[0], towns[0]);
					onLink = true;
				}
			}
			if (trunk != null && !onLink)
			{
				LevelGrid(trunk);
			}

			// 2. Main roads: the Gabriel graph of towns and villages (and the north gate), strongest links first.
			List<(double x, double z, double pop, string name)> nodes = new List<(double, double, double, string)>();
			foreach (Places.Place p in towns)
			{
				nodes.Add((p.X, p.Z, p.Population, p.Name));
			}
			foreach (Places.Place p in villages)
			{
				nodes.Add((p.X, p.Z, p.Population, p.Name));
			}
			NorthGate(out double nx, out double nz);
			// Told apart by its index, not its name, so a village may be given any name (see Names).
			int north = nodes.Count;
			nodes.Add((nx, nz, 3000.0, "north"));
			List<(int a, int b, double g)> links = Gabriel(nodes);
			links.Sort((p, q) => q.g != p.g ? q.g.CompareTo(p.g) : (p.a * 1000 + p.b).CompareTo(q.a * 1000 + q.b));
			// Main roads first, then minor ones: a smaller road is always built after the bigger roads it meets, so it is the one that
			// takes the other's height where they overlap.
			for (int pass = 0; pass < 2; pass++)
			{
				for (int k = 0; k < links.Count; k++)
				{
					(int a, int b, double _) = links[k];
					bool main = k < links.Count / 3 || a == north || b == north;
					if (main != (pass == 0))
					{
						continue;
					}
					foreach (Road r in Route(main ? RoadKind.Primary : RoadKind.Secondary, nodes[a].name + " - " + nodes[b].name, nodes[a].x, nodes[a].z, nodes[b].x, nodes[b].z, false))
					{
						if (b == north && r.X[r.Count - 1] == nodes[b].x && r.Z[r.Count - 1] == nodes[b].z)
						{
							Extend(r, false);
						}
					}
				}
			}

			// The circuit's road, from its paddock gate to the nearest main or minor road: routed from a point out beyond the gate (the
			// cells round the circuit are closed), drawn from the gate itself.
			if (Circuit.Exists)
			{
				List<int> path = router.Find(RoadKind.Secondary, Circuit.GateOutX, Circuit.GateOutZ, 0.0, 0.0, (int)RoadKind.Secondary);
				if (path != null)
				{
					CircuitRoad = Build(RoadKind.Secondary, "Circuit road", path, Circuit.GateX, Circuit.GateZ, double.NaN, 0.0, 60.0).Find(r => r.X[0] == Circuit.GateX && r.Z[0] == Circuit.GateZ);
				}
			}

			// 3. Streets: each town laid out ring by ring (TownPlan.cs), each village's grown out from its roads.
			for (int i = 0; i < Places.All.Count; i++)
			{
				Places.Place p = Places.All[i];
				if (p.Kind == PlaceKind.Town)
				{
					Plan(new Rng(Noise.Mix(WorldGen.Seed + 7000UL + (ulong)i)), p);
				}
				else if (p.Kind == PlaceKind.Village)
				{
					Grow(new Rng(Noise.Mix(WorldGen.Seed + 7000UL + (ulong)i)), p);
				}
			}

			// 4. A lane from each hamlet to the nearest road, and to some neighbouring hamlets.
			foreach (Places.Place h in hamlets)
			{
				RouteToNetwork(RoadKind.Lane, h.Name + " lane", h.X, h.Z, RoadKind.Lane);
			}
			// Then the back roads joined up into a web (Links).
			Links(towns, villages, hamlets);

			// The rally stage's track, from the back of its service area to the nearest lane or bigger road; the hill climb's lane, from
			// its foot.
			if (Rally.Exists)
			{
				RallyAccess = RallyTrack();
			}
			if (HillClimb.Exists)
			{
				ClimbAccess = ClimbLane();
			}

			// 5. Farm tracks off the lanes and minor roads, and footpaths on from the dead ends of streets; then many of the country's
			// dead ends carried on to another road.
			Tracks(new Rng(Noise.Mix(WorldGen.Seed + 9000UL)));
			Footpaths(new Rng(Noise.Mix(WorldGen.Seed + 9500UL)));
			Throughs(new Rng(Noise.Mix(WorldGen.Seed + 9700UL)));
			// The farms' and roadside houses' drives, each with its mailbox.
			Drives(new Rng(Noise.Mix(WorldGen.Seed + 9800UL)));

			// The left-turn bays, before the junctions: the roads widened for them are cut and met at their drawn width.
			Bays();
			// The junctions, now every road is in, and the dead ends; then the samples near bridges.
			Junctions();
			UnpavedMouths();
			DeadEnds();
			Abutments();
			Index();

			// 6. Parks in the towns' blocks and by their rivers, with paths through them, and trails round the lakes: the blocks are
			// found between the roads, so after the index; the paths meet roads under their surface and need no junctions.
			Parks.Build();
			foreach (Road road in Roads)
			{
				road.Tilt ??= new double[road.Count];
			}
			Abutments();
			Index();
			FinishHubs();
			Tuck();
			Lift = 0.5 - SpawnY;

			// 7. The retail park and businesses on the main roads, now the roads are fixed; then the benches, clear of them.
			Town.Build();
			Parks.Furnish();

			// 8. The road signs, last: they keep off the roads, lots and parks.
			Signs.Build();
		}

		/// <summary>
		/// The rally stage as a road: its loop closed (the last sample on the first), its straight held to a straight grade between the
		/// land at its ends (the service area beside it is level across and follows that grade), the rest given its height as any road's
		/// is. It is not put in the segments or marked in the router: no road joins or follows it, and its ground is closed to them.
		/// </summary>
		private static void AddRally()
		{
			List<(double x, double z)> points = new List<(double x, double z)>(Rally.Count + 1);
			for (int i = 0; i < Rally.Count; i++)
			{
				points.Add((Rally.X[i], Rally.Z[i]));
			}
			points.Add((Rally.X[0], Rally.Z[0]));
			Road road = Make(RoadKind.Rally, "Rally stage", points);
			road.Loop = true;
			int n = road.Count;
			int straight = 0;
			while (straight + 1 < n && road.S[straight + 1] <= Rally.StraightLength)
			{
				straight++;
			}
			double y0 = WorldGen.Base(road.X[0], road.Z[0]), y1 = WorldGen.Base(road.X[straight], road.Z[straight]);
			List<(int idx, double y)> pins = new List<(int, double)>();
			for (int i = 0; i <= straight; i++)
			{
				pins.Add((i, y0 + (y1 - y0) * road.S[i] / road.S[straight]));
			}
			pins.Add((n - 1, y0));
			Class cl = Classes[(int)RoadKind.Rally];
			Profile(road, cl.Grade, cl.Window, pins);
			Roads.Add(road);
			Rally.Road = road;
		}

		/// <summary>
		/// The hill climb as a road: its start straight held to a straight grade between the land at its ends (the paddock beside it is
		/// level across and follows that grade), and the turning area's stretch at the top likewise, no steeper than 6%; the rest given
		/// its height as any road's is, held to 13%. It is not put in the segments or marked in the router: no road joins or follows it,
		/// and its ground is closed to them; its lane meets its foot end to end.
		/// </summary>
		private static void AddClimb()
		{
			List<(double x, double z)> points = new List<(double x, double z)>(HillClimb.Count);
			for (int i = 0; i < HillClimb.Count; i++)
			{
				points.Add((HillClimb.X[i], HillClimb.Z[i]));
			}
			Road road = Make(RoadKind.Climb, "Hill climb", points);
			int n = road.Count;
			int straight = 0;
			while (straight + 1 < n && road.S[straight + 1] <= HillClimb.StartLength)
			{
				straight++;
			}
			int top = n - 1;
			while (top > 0 && road.S[n - 1] - road.S[top - 1] <= HillClimb.TopLength)
			{
				top--;
			}
			List<(int idx, double y)> pins = new List<(int, double)>();
			double y0 = WorldGen.Base(road.X[0], road.Z[0]), y1 = WorldGen.Base(road.X[straight], road.Z[straight]);
			for (int i = 0; i <= straight; i++)
			{
				pins.Add((i, y0 + (y1 - y0) * road.S[i] / road.S[straight]));
			}
			double t0 = WorldGen.Base(road.X[top], road.Z[top]), run = road.S[n - 1] - road.S[top];
			double t1 = WorldGen.Base(road.X[n - 1], road.Z[n - 1]);
			t1 = t0 + Math.Max(-0.06 * run, Math.Min(0.06 * run, t1 - t0));
			for (int i = top; i < n; i++)
			{
				pins.Add((i, t0 + (t1 - t0) * (road.S[i] - road.S[top]) / run));
			}
			Class cl = Classes[(int)RoadKind.Climb];
			Profile(road, cl.Grade, cl.Window, pins);
			Roads.Add(road);
			HillClimb.Road = road;
		}

		/// <summary>
		/// The hill climb's lane to the nearest lane or bigger road: routed from a point just behind its foot (where its fence opens),
		/// drawn from the foot itself straight back in line with the start straight, so the two roads meet end to end at one height, then
		/// rounded into the route; ended where its line first meets a road (as the rally's track is).
		/// </summary>
		private static Road ClimbLane()
		{
			Road climb = HillClimb.Road;
			List<int> path = router.Find(RoadKind.Lane, HillClimb.AccessOutX, HillClimb.AccessOutZ, 0.0, 0.0, (int)RoadKind.Lane);
			if (path == null || climb == null)
			{
				return null;
			}
			double fx = climb.X[0], fz = climb.Z[0];
			double bx = (HillClimb.AccessOutX - fx) / HillClimb.AccessBack, bz = (HillClimb.AccessOutZ - fz) / HillClimb.AccessBack;
			// The straight back (three points, so the rounding leaves its first stretch in line), then every other routed cell from the
			// first clear of the foot (the first cells, round the point it was routed from, would only add a kink).
			List<(double x, double z)> pts = new List<(double x, double z)> { (fx, fz), (fx + bx * 40.0, fz + bz * 40.0), (HillClimb.AccessOutX, HillClimb.AccessOutZ) };
			double endY = double.NaN, lx = HillClimb.AccessOutX, lz = HillClimb.AccessOutZ;
			int kept = 0;
			foreach (int c in path)
			{
				double cx = router.X(c), cz = router.Z(c);
				if (kept == 0 && (cx - fx) * (cx - fx) + (cz - fz) * (cz - fz) < 180.0 * 180.0)
				{
					continue;
				}
				if (segments.Intersect(lx, lz, cx, cz, -1, out double ix, out double iz, out double iy))
				{
					pts.Add((ix, iz));
					endY = iy;
					break;
				}
				if (kept++ % 2 == 0)
				{
					pts.Add((cx, cz));
				}
				lx = cx;
				lz = cz;
			}
			if (double.IsNaN(endY))
			{
				if (!segments.Snap(lx, lz, 160.0, -1, out double sx, out double sz, out double sy))
				{
					return null;
				}
				pts.Add((sx, sz));
				endY = sy;
			}
			Road road = Make(RoadKind.Lane, "Hill climb lane", Smooth(pts, 1, Classes[(int)RoadKind.Lane].Rounds));
			if (road.Count < 3)
			{
				return null;
			}
			// Its first stretch carries on the start straight's grade, so the two surfaces meet in line.
			double grade = (climb.Y[1] - climb.Y[0]) / Math.Max(1e-6, climb.S[1]);
			List<(int idx, double y)> pins = new List<(int, double)> { (0, climb.Y[0]) };
			for (int i = 1; i < road.Count - 1 && road.S[i] <= 30.0; i++)
			{
				pins.Add((i, climb.Y[0] - grade * road.S[i]));
			}
			pins.Add((road.Count - 1, endY));
			Add(road, pins);
			foreach (int c in path)
			{
				router.Mark(c, RoadKind.Lane);
			}
			return road;
		}

		/// <summary>
		/// The rally service area's track to the nearest lane or bigger road: routed from a point out beyond the service area's back
		/// (the cells round the stage are closed), drawn from the back itself, and ended where its line first meets a road. (A route
		/// reaches a road at the first cell the road's samples are in; a road can cross a cell's corner with none in it, and a track
		/// built to the cell's road ran across the road and hooked back to it.) Its first 30 units are held level with the yard.
		/// </summary>
		private static Road RallyTrack()
		{
			List<int> path = router.Find(RoadKind.Track, Rally.AccessOutX, Rally.AccessOutZ, 0.0, 0.0, (int)RoadKind.Lane);
			if (path == null)
			{
				return null;
			}
			List<(double x, double z)> pts = new List<(double x, double z)> { (Rally.AccessX, Rally.AccessZ) };
			double endY = double.NaN, lx = Rally.AccessX, lz = Rally.AccessZ;
			foreach (int c in path)
			{
				double cx = router.X(c), cz = router.Z(c);
				if (segments.Intersect(lx, lz, cx, cz, -1, out double ix, out double iz, out double iy))
				{
					pts.Add((ix, iz));
					endY = iy;
					break;
				}
				pts.Add((cx, cz));
				lx = cx;
				lz = cz;
			}
			if (double.IsNaN(endY))
			{
				if (!segments.Snap(lx, lz, 160.0, -1, out double sx, out double sz, out double sy))
				{
					return null;
				}
				pts.Add((sx, sz));
				endY = sy;
			}
			Class cl = Classes[(int)RoadKind.Track];
			Road road = Make(RoadKind.Track, "Rally service road", Smooth(pts, cl.Keep, cl.Rounds));
			if (road.Count < 3)
			{
				return null;
			}
			// Its bed level with the yard's levelled ground (the stage's height beside it, less the yard's own drop and bed: see Town.Fit
			// and Town.Ground), so the bank round the yard's back does not rise through its ribbon.
			Road stage = Rally.Road;
			Locate(stage, Rally.ServiceS, out int si, out double st);
			double yard = stage.Y[si] + (stage.Y[si + 1] - stage.Y[si]) * st - TrackDepth + 0.1 - Town.Bed + TrackDepth;
			List<(int idx, double y)> pins = new List<(int, double)> { (0, yard) };
			for (int i = 1; i < road.Count - 1 && road.S[i] <= 30.0; i++)
			{
				pins.Add((i, pins[0].y));
			}
			pins.Add((road.Count - 1, endY));
			Add(road, pins);
			foreach (int c in path)
			{
				router.Mark(c, RoadKind.Track);
			}
			return road;
		}

		// ---- paths added from outside (parks and trails) ---------------------------------------------------------

		/// <summary>
		/// A footpath along <paramref name="points"/> (corners rounded, resampled), its ends at the heights given (NaN: the land's), if it
		/// is at least <paramref name="least"/> long. For <see cref="Parks"/>, while the layout is built.
		/// </summary>
		internal static Road AddPath(List<(double x, double z)> points, string name, double startY, double endY, double least)
		{
			if (points.Count < 2)
			{
				return null;
			}
			Road road = Make(RoadKind.Path, name, Lines.Resample(Rounded(points), Step));
			if (road.Count < 3 || road.S[road.Count - 1] < least)
			{
				return null;
			}
			List<(int idx, double y)> pins = new List<(int, double)>
			{
				(0, double.IsNaN(startY) ? WorldGen.Base(road.X[0], road.Z[0]) : startY),
				(road.Count - 1, double.IsNaN(endY) ? WorldGen.Base(road.X[road.Count - 1], road.Z[road.Count - 1]) : endY),
			};
			Add(road, pins);
			return road;
		}

		/// <summary>The nearest point within <paramref name="radius"/> on any road, and the road's height there (while the layout is built).</summary>
		internal static bool SnapRoad(double x, double z, double radius, out double px, out double pz, out double py)
		{
			return segments.Snap(x, z, radius, -1, out px, out pz, out py);
		}

		/// <summary>Where segment (ax, az)-(bx, bz) first crosses a road, and the road's height there (while the layout is built).</summary>
		internal static bool CrossRoad(double ax, double az, double bx, double bz, out double ix, out double iz, out double iy)
		{
			return segments.Intersect(ax, az, bx, bz, -1, out ix, out iz, out iy);
		}

		/// <summary>A footpath to the nearest lane or bigger road from (x, z), along the router's grid (while the layout is built).</summary>
		internal static List<Road> PathToNetwork(string name, double x, double z)
		{
			return RouteToNetwork(RoadKind.Path, name, x, z, RoadKind.Lane);
		}

		// ---- the edges ---------------------------------------------------------------------------------------------

		/// <summary>Where the trunk road meets the west (or east) edge: the lowest open ground on the edge line, between 1 and 8 km from the coast.</summary>
		private static void Gate(bool west, out double x, out double z)
		{
			x = (west ? -1.0 : 1.0) * (WorldGen.Half - WorldGen.WallDepth - 400.0);
			z = 0.0;
			double lowest = double.MaxValue;
			for (double t = -WorldGen.Half + 3000.0; t < 8000.0; t += 100.0)
			{
				double inland = WorldGen.Inland(x, t);
				if (inland < 1000.0 || inland > 8000.0 || !double.IsNaN(Rivers.SurfaceAt(x, t)))
				{
					continue;
				}
				double h = WorldGen.Base(x, t) + (Rivers.Distance(x, t, out double plain) < plain + 100.0 ? 1000.0 : 0.0);
				if (h < lowest)
				{
					lowest = h;
					z = t;
				}
			}
		}

		/// <summary>Where the road over the mountains meets the north edge: the lowest point on the edge line (a pass).</summary>
		private static void NorthGate(out double x, out double z)
		{
			z = WorldGen.Half - WorldGen.WallDepth - 400.0;
			x = 0.0;
			double lowest = double.MaxValue;
			for (double t = -12000.0; t <= 12000.0; t += 100.0)
			{
				if (!double.IsNaN(Rivers.SurfaceAt(t, z)))
				{
					continue;
				}
				double h = WorldGen.Base(t, z);
				if (h < lowest)
				{
					lowest = h;
					x = t;
				}
			}
		}

		/// <summary>
		/// Carries a road that ends at a gate on, level, into the edge wall, ending at a tunnel mouth: the road goes on to somewhere
		/// outside the world. Returns the longer road, which takes the old one's place in the network.
		/// </summary>
		private static Road Extend(Road road, bool atStart)
		{
			Road original = road;
			int end = atStart ? 0 : road.Count - 1;
			double dx, dz;
			// Straight out through the edge: the nearest edge's outward direction.
			if (Math.Abs(road.X[end]) > Math.Abs(road.Z[end]))
			{
				dx = Math.Sign(road.X[end]);
				dz = 0.0;
			}
			else
			{
				dx = 0.0;
				dz = 1.0;
			}
			// The route can reach the gate from a little beyond it and turn back; the road is cut at its outermost point near the end,
			// so the way into the wall carries straight on instead of doubling back over the road.
			int outer = end;
			for (int k = 0; k < Math.Min(60, road.Count - 2); k++)
			{
				int i = atStart ? k : road.Count - 1 - k;
				if (road.X[i] * dx + road.Z[i] * dz > road.X[outer] * dx + road.Z[outer] * dz)
				{
					outer = i;
				}
			}
			if (outer != end)
			{
				road = Trim(road, atStart ? outer : 0, atStart ? road.Count - 1 : outer);
				end = atStart ? 0 : road.Count - 1;
			}
			int add = (int)(1100.0 / Step);
			int n = road.Count + add;
			Road longer = new Road { Kind = road.Kind, Name = road.Name, Half = road.Half, X = new double[n], Z = new double[n], Y = new double[n], S = new double[n], Bridge = new bool[n], Over = new bool[n] };
			int offset = atStart ? add : 0;
			Array.Copy(road.X, 0, longer.X, offset, road.Count);
			Array.Copy(road.Z, 0, longer.Z, offset, road.Count);
			Array.Copy(road.Y, 0, longer.Y, offset, road.Count);
			Array.Copy(road.Bridge, 0, longer.Bridge, offset, road.Count);
			Array.Copy(road.Over, 0, longer.Over, offset, road.Count);
			for (int k = 1; k <= add; k++)
			{
				int i = atStart ? add - k : road.Count - 1 + k;
				longer.X[i] = road.X[end] + dx * Step * k;
				longer.Z[i] = road.Z[end] + dz * Step * k;
				longer.Y[i] = road.Y[end];
			}
			Lengths(longer);
			int at = Roads.IndexOf(original);
			Roads[at] = longer;
			segments.Replace(at, original, longer);
			int tip = atStart ? 0 : n - 1;
			Portals.Add(new Portal { X = longer.X[tip], Z = longer.Z[tip], Y = longer.Y[tip], DirX = dx, DirZ = dz, Half = longer.Half, Road = at });
			return longer;
		}

		/// <summary>A copy of samples <paramref name="a"/> to <paramref name="b"/> of a road (lengths counted afresh).</summary>
		private static Road Trim(Road road, int a, int b)
		{
			int n = b - a + 1;
			Road cut = new Road { Kind = road.Kind, Name = road.Name, Half = road.Half, X = new double[n], Z = new double[n], Y = new double[n], S = new double[n], Bridge = new bool[n], Over = new bool[n] };
			Array.Copy(road.X, a, cut.X, 0, n);
			Array.Copy(road.Z, a, cut.Z, 0, n);
			Array.Copy(road.Y, a, cut.Y, 0, n);
			Array.Copy(road.Bridge, a, cut.Bridge, 0, n);
			Array.Copy(road.Over, a, cut.Over, 0, n);
			Lengths(cut);
			return cut;
		}

		// ---- links -------------------------------------------------------------------------------------------------

		/// <summary>The Gabriel graph of the nodes, each edge with its gravity (population times population over distance squared).</summary>
		private static List<(int a, int b, double g)> Gabriel(List<(double x, double z, double pop, string name)> nodes)
		{
			List<(int, int, double)> edges = new List<(int, int, double)>();
			for (int a = 0; a < nodes.Count; a++)
			{
				for (int b = a + 1; b < nodes.Count; b++)
				{
					double mx = (nodes[a].x + nodes[b].x) * 0.5, mz = (nodes[a].z + nodes[b].z) * 0.5;
					double dx = nodes[a].x - nodes[b].x, dz = nodes[a].z - nodes[b].z;
					double r2 = (dx * dx + dz * dz) * 0.25;
					bool empty = true;
					for (int k = 0; k < nodes.Count && empty; k++)
					{
						if (k != a && k != b)
						{
							double kx = nodes[k].x - mx, kz = nodes[k].z - mz;
							empty = kx * kx + kz * kz >= r2;
						}
					}
					if (empty)
					{
						edges.Add((a, b, nodes[a].pop * nodes[b].pop / (dx * dx + dz * dz)));
					}
				}
			}
			return edges;
		}

		// ---- drives ------------------------------------------------------------------------------------------------

		/// <summary>
		/// A home on a drive: the house at the drive's end (none for a farm: its yard is the place's own), and the mailbox at the drive's
		/// mouth beside the road it comes off, facing that road.
		/// </summary>
		internal struct Home
		{
			/// <summary>The house's middle, and the way from the road to it (its front faces back down the drive).</summary>
			public double X, Z, DirX, DirZ;
			public bool House;
			/// <summary>The mailbox, and the way it faces (towards the road).</summary>
			public double MailX, MailZ, MailDirX, MailDirZ;
		}

		internal static readonly List<Home> Homes = new List<Home>();

		/// <summary>A road ending this near the sample a farm's lane is split at for its drive is brought to end there.</summary>
		private const double MeetMove = 6.0;

		/// <summary>A farm's lane no longer than this that still ends at the farm becomes its drive.</summary>
		private const double DriveLongest = 600.0;

		/// <summary>A roadside house: its width (along the road) and depth.</summary>
		internal const double HomeWidth = 22.0, HomeDepth = 16.0;

		/// <summary>
		/// Drives. Real back roads have few dead ends, but the farms and houses along them each have a drive: a short gravel way off the
		/// road to a yard, with a mailbox at its mouth (the owner's ask). So, once the back roads are joined up: a farm whose lane is
		/// still a short spur ending at it (its yard the only thing at that end) has the lane made its drive; and along the lanes and
		/// minor roads out in the country, every few hundred units, a house set back on a drive of its own, where the ground lets one
		/// in (not steep, no water, no other road near, room for the house). Each gets its mailbox.
		/// </summary>
		private static void Drives(Rng rng)
		{
			// Farms' lanes that are still spurs.
			foreach (Places.Place p in Places.All)
			{
				if (p.Kind != PlaceKind.Hamlet)
				{
					continue;
				}
				int lane = -1, touching = 0;
				foreach (int q in segments.RoadsNear(p.X, p.Z, 30.0))
				{
					Road road = Roads[q];
					if (road.Kind > RoadKind.Lane || !segments.Nearest(q, p.X, p.Z, 25.0, out double d, out int _, out double _) || d >= 25.0)
					{
						continue;
					}
					touching++;
					if (Math.Abs(road.X[0] - p.X) < 1.0 && Math.Abs(road.Z[0] - p.Z) < 1.0)
					{
						lane = q;
					}
				}
				if (lane < 0 || touching != 1)
				{
					continue;
				}
				// The way from the farm to the first road that meets its lane: the whole lane if it is a short spur, else the stretch up to
				// where the first road joins it (the rest stays a lane).
				Road spur = Roads[lane];
				int e = -1;
				for (int i = 2; i < spur.Count && spur.S[i] <= DriveLongest; i++)
				{
					if (segments.Snap(spur.X[i], spur.Z[i], i == spur.Count - 1 ? spur.Half + 12.0 : 4.0, lane, out double _, out double _, out double _, RoadKind.Lane))
					{
						e = i;
						break;
					}
				}
				if (e < 0 || spur == ClimbAccess || spur.Bridge[e] || spur.S[e] < 40.0)
				{
					continue;
				}
				int joined = segments.Hit;
				// The road that meets the lane there ends on it a few units from the sample it is split at: its end goes to that sample,
				// so the drive, the lane and it end at one point. Ending apart, the drive and the lane met a through way off the farm at
				// three points and the joint between them left a wedge of ground showing (Farm 82, the lane graph's lines over it).
				if (e < spur.Count - 1)
				{
					Road other = Roads[joined];
					for (int k = 0; k < other.Count; k += other.Count - 1)
					{
						double dx = other.X[k] - spur.X[e], dz = other.Z[k] - spur.Z[e];
						if (dx * dx + dz * dz < MeetMove * MeetMove)
						{
							other.X[k] = spur.X[e];
							other.Z[k] = spur.Z[e];
							Lengths(other);
							segments.Replace(joined, other, other);
							break;
						}
					}
				}
				Road drive = e == spur.Count - 1 ? spur : Split(lane, e);
				drive.Kind = RoadKind.Drive;
				drive.Half = HalfOf(RoadKind.Drive);
				drive.Name = p.Name + " drive";
				Home farm = new Home { X = p.X, Z = p.Z, House = false };
				Mailbox(ref farm, drive, drive.Count - 1, drive.Count - 4, Roads[joined].Half);
				Homes.Add(farm);
			}
			// Houses along the back roads.
			int count = Roads.Count;
			for (int r = 0; r < count; r++)
			{
				Road road = Roads[r];
				if ((road.Kind != RoadKind.Lane && road.Kind != RoadKind.Secondary) || road == ClimbAccess || road == CircuitRoad || road.Count < 12)
				{
					continue;
				}
				double next = rng.Range(150.0, 600.0);
				for (int i = 4; i < road.Count - 5; i++)
				{
					if (road.S[i] < next || road.Bridge[i] || road.S[i] < 60.0 || road.S[road.Count - 1] - road.S[i] < 60.0)
					{
						continue;
					}
					next = road.S[i] + rng.Range(250.0, 700.0);
					if (InPlace(road.X[i], road.Z[i]) || rng.Next() > 0.6)
					{
						continue;
					}
					HomeOn(rng, road, r, i, rng.Next() < 0.5 ? -1 : 1, rng.Range(50.0, 130.0));
				}
			}
		}

		/// <summary>
		/// Splits road r at sample <paramref name="at"/>: road r keeps its samples from there on (it keeps its index, so what refers to it
		/// still does), and its samples up to there, heights and all, become a new road, added and returned. Both have sample
		/// <paramref name="at"/>, where they meet.
		/// </summary>
		private static Road Split(int r, int at)
		{
			Road old = Roads[r];
			Road head = Part(old, 0, at), rest = Part(old, at, old.Count - 1);
			Roads[r] = rest;
			segments.Replace(r, old, rest);
			Roads.Add(head);
			segments.Add(Roads.Count - 1, head);
			return head;
		}

		/// <summary>A copy of samples a to b of a road, as a road of its own.</summary>
		private static Road Part(Road road, int a, int b)
		{
			int n = b - a + 1;
			Road part = new Road { Kind = road.Kind, Name = road.Name, Half = road.Half, X = new double[n], Z = new double[n], Y = new double[n], S = new double[n], Bridge = new bool[n], Over = new bool[n] };
			Array.Copy(road.X, a, part.X, 0, n);
			Array.Copy(road.Z, a, part.Z, 0, n);
			Array.Copy(road.Y, a, part.Y, 0, n);
			Array.Copy(road.Bridge, a, part.Bridge, 0, n);
			Array.Copy(road.Over, a, part.Over, 0, n);
			Lengths(part);
			return part;
		}

		/// <summary>A house on a drive off <paramref name="road"/> at sample i, to the given side, if the ground and the roads round let one in.</summary>
		private static void HomeOn(Rng rng, Road road, int r, int i, int side, double length)
		{
			double tx = road.X[i + 1] - road.X[i - 1], tz = road.Z[i + 1] - road.Z[i - 1];
			double tl = Math.Sqrt(tx * tx + tz * tz);
			if (tl <= 0.0)
			{
				return;
			}
			tx /= tl;
			tz /= tl;
			double angle = Atan2(tx * side, -tz * side) + rng.Range(-0.2, 0.2);
			double bend = rng.Range(-0.004, 0.004);
			Class cl = Classes[(int)RoadKind.Drive];
			List<(double x, double z)> pts = new List<(double, double)> { (road.X[i], road.Z[i]) };
			double x = road.X[i], z = road.Z[i], h = WorldGen.Base(x, z);
			for (double s = Step; s <= length + 1e-6; s += Step)
			{
				angle += bend * Step;
				double nx = x + DetMath.Cos(angle) * Step, nz = z + DetMath.Sin(angle) * Step;
				double nh = WorldGen.Base(nx, nz);
				if (!Clear(nx, nz, r) || (s > road.Half + 4.0 && Math.Abs(nh - h) / Step > cl.Grade * 1.2))
				{
					return;
				}
				// Clear of the road it leaves, past its mouth.
				if (s > 24.0 && segments.Nearest(r, nx, nz, road.Half + 12.0, out double back, out int _, out double _) && back < road.Half + 12.0)
				{
					return;
				}
				// No other road near it.
				if (s > road.Half + 4.0 && segments.Snap(nx, nz, 26.0, r, out double _, out double _, out double _))
				{
					return;
				}
				pts.Add((nx, nz));
				x = nx;
				z = nz;
				h = nh;
			}
			double ux = DetMath.Cos(angle), uz = DetMath.Sin(angle);
			// The house beyond the drive's end, across it; room for it, level enough, away from every road and other house.
			double cx = x + ux * (HomeDepth * 0.5 + 8.0), cz = z + uz * (HomeDepth * 0.5 + 8.0);
			double lo = double.MaxValue, hi = double.MinValue;
			for (int a = -1; a <= 1; a++)
			{
				for (int b = -1; b <= 1; b++)
				{
					double px = cx + uz * a * (HomeWidth * 0.5 + 4.0) + ux * b * (HomeDepth * 0.5 + 4.0);
					double pz = cz - ux * a * (HomeWidth * 0.5 + 4.0) + uz * b * (HomeDepth * 0.5 + 4.0);
					// 18 from any road's line, and from the trunk's its half width more (80 across since 0.34.0: 18 from its line is on it).
					if (!Clear(px, pz, -1) || segments.Snap(px, pz, 18.0, -1, out double _, out double _, out double _)
						|| segments.Snap(px, pz, Classes[0].Half + 10.0, -1, out double _, out double _, out double _, RoadKind.Trunk))
					{
						return;
					}
					double g = WorldGen.Base(px, pz);
					lo = Math.Min(lo, g);
					hi = Math.Max(hi, g);
				}
			}
			if (hi - lo > 6.0)
			{
				return;
			}
			foreach (Home other in Homes)
			{
				if ((other.X - cx) * (other.X - cx) + (other.Z - cz) * (other.Z - cz) < 90.0 * 90.0)
				{
					return;
				}
			}
			Road drive = Make(RoadKind.Drive, "Drive", pts);
			if (drive.Count < 5)
			{
				return;
			}
			Add(drive, new List<(int, double)> { (0, road.Y[i]), (drive.Count - 1, WorldGen.Base(x, z)) });
			Home home = new Home { X = cx, Z = cz, DirX = ux, DirZ = uz, House = true };
			Mailbox(ref home, drive, 0, 3, road.Half);
			Homes.Add(home);
		}

		/// <summary>Whether a drive or a house may stand at (x, z): dry, off the river's banks, out of the places and the courses' ground.</summary>
		private static bool Clear(double x, double z, int r)
		{
			return double.IsNaN(Rivers.SurfaceAt(x, z)) && Rivers.Distance(x, z, out double plain) >= plain * 0.5 + 25.0 && !InPlace(x, z) && !Circuit.Fenced(x, z, 40.0) && !Rally.Fenced(x, z, 60.0) && !HillClimb.Fenced(x, z, HillClimb.Fence) && !InTown(x, z);
		}

		/// <summary>
		/// The mailbox of a drive whose mouth is sample <paramref name="mouth"/> (on a road <paramref name="half"/> wide), sample
		/// <paramref name="inward"/> a little way up it: just past the road's verge, beside the drive, facing the road.
		/// </summary>
		private static void Mailbox(ref Home home, Road drive, int mouth, int inward, double half)
		{
			double ix = drive.X[inward] - drive.X[mouth], iz = drive.Z[inward] - drive.Z[mouth];
			double il = Math.Sqrt(ix * ix + iz * iz);
			ix /= il;
			iz /= il;
			double out_ = half + Verge + 1.5, beside = drive.Half + EdgeOf(RoadKind.Drive) + 2.0;
			home.MailX = drive.X[mouth] + ix * out_ + iz * beside;
			home.MailZ = drive.Z[mouth] + iz * out_ - ix * beside;
			home.MailDirX = -ix;
			home.MailDirZ = -iz;
		}

		// ---- back roads joined up ----------------------------------------------------------------------------------

		/// <summary>A link is built where the way by road is more than this many times the straight line (or there is none).</summary>
		private const double LinkDetour = 1.6;

		/// <summary>Links are sought between places no closer than this, and no further apart.</summary>
		private const double LinkShortest = 500.0;
		private const double LinkLongest = 4200.0;

		/// <summary>
		/// The back roads joined up. A lane from each hamlet to the nearest road makes a tree: every farm on its own branch, the country
		/// between the branches empty, and a drive from one farm to the next going the long way round by the main roads (the owner's
		/// report: real back roads are a web with hardly a dead end). So, as real lanes came about between neighbouring farms and
		/// villages: the neighbours are the Gabriel graph of the hamlets, villages and towns (as for the main roads), and for each pair,
		/// nearest first, if the way by the paved roads already built (<see cref="RoadGraph"/>) is more than <see cref="LinkDetour"/>
		/// times the straight line, a lane is routed between them. It is routed with following a road dearer than for other roads (so it
		/// takes the new way across country, through woods and over streams, rather than the long way it would replace) and kept out of
		/// the towns' and villages' ground off their roads; and it is built only if its way is much shorter than the one by road.
		/// </summary>
		private static void Links(List<Places.Place> towns, List<Places.Place> villages, List<Places.Place> hamlets)
		{
			List<Places.Place> nodes = new List<Places.Place>();
			nodes.AddRange(towns);
			nodes.AddRange(villages);
			nodes.AddRange(hamlets);
			List<(double x, double z, double pop, string name)> points = new List<(double, double, double, string)>();
			foreach (Places.Place p in nodes)
			{
				points.Add((p.X, p.Z, p.Population, p.Name));
			}
			List<(int a, int b, double d)> pairs = new List<(int, int, double)>();
			foreach ((int a, int b, double _) in Gabriel(points))
			{
				// Towns and villages are joined by the main roads already: only pairs with a hamlet in them.
				if (nodes[a].Kind != PlaceKind.Hamlet && nodes[b].Kind != PlaceKind.Hamlet)
				{
					continue;
				}
				double dx = nodes[a].X - nodes[b].X, dz = nodes[a].Z - nodes[b].Z;
				double d = Math.Sqrt(dx * dx + dz * dz);
				if (d >= LinkShortest && d <= LinkLongest)
				{
					pairs.Add((a, b, d));
				}
			}
			pairs.Sort((p, q) => p.d != q.d ? p.d.CompareTo(q.d) : (p.a * 4096 + p.b).CompareTo(q.a * 4096 + q.b));
			RoadGraph graph = links = new RoadGraph();
			int built = 0;
			double length = 0.0;
			foreach ((int a, int b, double d) in pairs)
			{
				graph.Catch();
				Places.Place pa = nodes[a], pb = nodes[b];
				int na = graph.Anchor(pa.X, pa.Z, pa.Kind == PlaceKind.Hamlet ? 300.0 : pa.Radius);
				int nb = graph.Anchor(pb.X, pb.Z, pb.Kind == PlaceKind.Hamlet ? 300.0 : pb.Radius);
				double byRoad = na >= 0 && nb >= 0 ? graph.Distance(na, nb, d * LinkDetour) : double.MaxValue;
				if (byRoad <= d * LinkDetour)
				{
					continue;
				}
				// From the hamlet's end (a town's or village's middle is in its streets).
				bool flip = pa.Kind != PlaceKind.Hamlet;
				Places.Place from = flip ? pb : pa, to = flip ? pa : pb;
				List<int> path = router.Find(RoadKind.Lane, from.X, from.Z, to.X, to.Z, -1, LinkShare, true);
				if (path == null || PathLength(path) > Math.Min(byRoad, d * LinkDetour) * 0.9)
				{
					continue;
				}
				foreach (Road r in Build(RoadKind.Lane, from.Name + " - " + to.Name, path, from.X, from.Z, to.X, to.Z))
				{
					built++;
					length += r.S[r.Count - 1];
				}
			}
			LinkCount = built;
			LinkLength = length;
		}

		/// <summary>How many back road links were built and their length, for the log and the preview.</summary>
		internal static int LinkCount;
		internal static double LinkLength;

		/// <summary>What a step along a road costs a link, over its length (other roads pay 0.33): enough that it shares a road for a short way, not so little that it goes the long way round.</summary>
		private const double LinkShare = 0.7;

		/// <summary>Length of a routed path through its cells' centres.</summary>
		private static double PathLength(List<int> path)
		{
			double total = 0.0;
			for (int k = 1; k < path.Count; k++)
			{
				double dx = router.X(path[k]) - router.X(path[k - 1]), dz = router.Z(path[k]) - router.Z(path[k - 1]);
				total += Math.Sqrt(dx * dx + dz * dz);
			}
			return total;
		}

		/// <summary>
		/// The paved roads (lanes and bigger) as a graph while the network is built: every sample a node, joined along its road and to
		/// any other road's sample within a junction's reach, for the way by road between two places. Roads are taken in as they are
		/// added (<see cref="Catch"/>). Lists in the order built and a heap that breaks ties by index, so the same on every machine.
		/// </summary>
		private sealed class RoadGraph
		{
			private const double Cell = 16.0;
			private const double Reach = 12.0;
			private readonly List<double> xs = new List<double>();
			private readonly List<double> zs = new List<double>();
			private readonly List<int> owner = new List<int>();
			private readonly List<List<(int to, double w)>> adj = new List<List<(int, double)>>();
			private readonly Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
			private int taken;
			private double[] dist = new double[0];

			/// <summary>Takes in the roads added since the last call.</summary>
			internal void Catch()
			{
				for (; taken < Roads.Count; taken++)
				{
					Road road = Roads[taken];
					if (road.Kind > RoadKind.Lane)
					{
						continue;
					}
					int first = xs.Count;
					for (int i = 0; i < road.Count; i++)
					{
						int n = xs.Count;
						xs.Add(road.X[i]);
						zs.Add(road.Z[i]);
						owner.Add(taken);
						adj.Add(new List<(int, double)>());
						if (i > 0)
						{
							double w = road.S[i] - road.S[i - 1];
							adj[n].Add((n - 1, w));
							adj[n - 1].Add((n, w));
						}
					}
					for (int n = first; n < xs.Count; n++)
					{
						foreach (int m in Near(xs[n], zs[n], Reach))
						{
							double d = Math.Sqrt((xs[m] - xs[n]) * (xs[m] - xs[n]) + (zs[m] - zs[n]) * (zs[m] - zs[n]));
							if (owner[m] != taken && d <= Reach)
							{
								adj[n].Add((m, d));
								adj[m].Add((n, d));
							}
						}
					}
					for (int n = first; n < xs.Count; n++)
					{
						long key = Key((int)Math.Floor(xs[n] / Cell), (int)Math.Floor(zs[n] / Cell));
						if (!grid.TryGetValue(key, out List<int> list))
						{
							grid[key] = list = new List<int>();
						}
						list.Add(n);
					}
				}
			}

			/// <summary>The node nearest (x, z) within <paramref name="most"/>, or -1.</summary>
			internal int Anchor(double x, double z, double most)
			{
				int best = -1;
				double bestD = most * most;
				foreach (int m in Near(x, z, most))
				{
					double d = (xs[m] - x) * (xs[m] - x) + (zs[m] - z) * (zs[m] - z);
					if (d < bestD)
					{
						bestD = d;
						best = m;
					}
				}
				return best;
			}

			/// <summary>The way by road from node a to node b, or <see cref="double.MaxValue"/> if it is longer than <paramref name="most"/>.</summary>
			internal double Distance(int a, int b, double most)
			{
				if (dist.Length < xs.Count)
				{
					dist = new double[xs.Count * 2];
					for (int k = 0; k < dist.Length; k++)
					{
						dist[k] = double.MaxValue;
					}
				}
				List<int> touched = new List<int> { a };
				Heap open = new Heap();
				dist[a] = 0.0;
				open.Push(0.0, a);
				double found = double.MaxValue;
				while (open.Count > 0)
				{
					int cur = open.Pop(out double d);
					if (d > dist[cur])
					{
						continue;
					}
					if (cur == b)
					{
						found = d;
						break;
					}
					foreach ((int to, double w) in adj[cur])
					{
						double next = d + w;
						if (next < dist[to] && next <= most)
						{
							if (dist[to] == double.MaxValue)
							{
								touched.Add(to);
							}
							dist[to] = next;
							open.Push(next, to);
						}
					}
				}
				foreach (int t in touched)
				{
					dist[t] = double.MaxValue;
				}
				return found;
			}

			private static long Key(int i, int j)
			{
				return ((long)i << 32) ^ (uint)j;
			}

			private IEnumerable<int> Near(double x, double z, double radius)
			{
				int i0 = (int)Math.Floor((x - radius) / Cell), i1 = (int)Math.Floor((x + radius) / Cell);
				int j0 = (int)Math.Floor((z - radius) / Cell), j1 = (int)Math.Floor((z + radius) / Cell);
				for (int j = j0; j <= j1; j++)
				{
					for (int i = i0; i <= i1; i++)
					{
						if (grid.TryGetValue(Key(i, j), out List<int> list))
						{
							foreach (int m in list)
							{
								yield return m;
							}
						}
					}
				}
			}
		}

		// ---- routing and building ----------------------------------------------------------------------------------

		/// <summary>A road from (ax, az) to (bx, bz): routed, and its new parts (where it does not follow a road already built) built.</summary>
		private static List<Road> Route(RoadKind kind, string name, double ax, double az, double bx, double bz, bool toNetwork)
		{
			List<int> path = router.Find(kind, ax, az, bx, bz, toNetwork ? (int)kind : -1);
			return path == null ? new List<Road>() : Build(kind, name, path, ax, az, toNetwork ? double.NaN : bx, bz);
		}

		/// <summary>A road from (x, z) to the nearest road of class <paramref name="joins"/> or bigger.</summary>
		private static List<Road> RouteToNetwork(RoadKind kind, string name, double x, double z, RoadKind joins)
		{
			List<int> path = router.Find(kind, x, z, 0.0, 0.0, (int)joins);
			return path == null ? new List<Road>() : Build(kind, name, path, x, z, double.NaN, 0.0);
		}

		/// <summary>
		/// Turns a routed path into roads: every stretch of the path not on a road already built becomes a road, from where it leaves the
		/// network (or the start) to where it joins it again (or the end). Ends that join the network are moved onto the nearest point of
		/// the road there, and pinned to its height. With <paramref name="level"/>, the start's height is held that far along (the circuit's
		/// road leaves its paddock level, or its bed and banks would rise through the paddock's edge). With <paramref name="fromStart"/>,
		/// the first stretch starts at (ax, az) though that is on a road (a through way from a road's dead end).
		/// </summary>
		private static List<Road> Build(RoadKind kind, string name, List<int> path, double ax, double az, double bx, double bz, double level = 0.0, bool fromStart = false)
		{
			List<Road> made = new List<Road>();
			int n = path.Count;
			int k = 0;
			while (k < n)
			{
				if (router.OnRoad(path[k]) && !(fromStart && k == 0))
				{
					k++;
					continue;
				}
				int s = k;
				while (k < n && (!router.OnRoad(path[k]) || (fromStart && k == 0)))
				{
					k++;
				}
				int e = k - 1;
				List<(double x, double z)> pts = new List<(double x, double z)>();
				List<(int idx, double y)> pins = new List<(int, double)>();
				double pinStart = double.NaN, pinEnd = double.NaN;
				if (s == 0)
				{
					pts.Add((ax, az));
				}
				else if (SnapJoin(router.X(path[s - 1]), router.Z(path[s - 1]), 140.0, out double px, out double pz, out double py))
				{
					ToEnd(kind, ref px, ref pz, ref py);
					pts.Add((px, pz));
					pinStart = py;
				}
				for (int c = s; c <= e; c++)
				{
					pts.Add((router.X(path[c]), router.Z(path[c])));
				}
				if (e == n - 1)
				{
					if (!double.IsNaN(bx))
					{
						pts.Add((bx, bz));
					}
					else if (SnapJoin(router.X(path[e]), router.Z(path[e]), 160.0, out double px2, out double pz2, out double py2))
					{
						ToEnd(kind, ref px2, ref pz2, ref py2);
						pts.Add((px2, pz2));
						pinEnd = py2;
					}
				}
				else if (SnapJoin(router.X(path[e + 1]), router.Z(path[e + 1]), 140.0, out double px3, out double pz3, out double py3))
				{
					// A through way whose route goes straight back along the road it starts from (its first cell the dead end, its next
					// on that road): the forced first stretch would snap back onto that road and lie on top of it, a second lane laid
					// along the first (four farms' lanes, their junctions' stop lines on the other's paving). Nothing to build there.
					if (fromStart && s == 0 && segments.Hit >= 0 && EndsAt(Roads[segments.Hit], ax, az))
					{
						continue;
					}
					ToEnd(kind, ref px3, ref pz3, ref py3);
					pts.Add((px3, pz3));
					pinEnd = py3;
				}
				if (pts.Count < 2)
				{
					continue;
				}
				Class cl = Classes[(int)kind];
				List<(double x, double z)> line = Wobble(Smooth(pts, cl.Keep, cl.Rounds), kind);
				line.Reverse();
				line = Unhook(line);
				line.Reverse();
				line = Unhook(line);
				if (kind == RoadKind.Lane)
				{
					line.Reverse();
					line = Unbeside(line, cl.Half, ref pinStart);
					line.Reverse();
					line = Unbeside(line, cl.Half, ref pinEnd);
					line.Reverse();
					line = Squared(line, ref pinStart);
					line.Reverse();
					line = Squared(line, ref pinEnd);
				}
				if (kind == RoadKind.Lane || kind == RoadKind.Street)
				{
					line.Reverse();
					line = Faired(line, cl.Half);
					line.Reverse();
					line = Faired(line, cl.Half);
				}
				Road road = Make(kind, name, line);
				if (road.Count < 6)
				{
					continue;
				}
				// A lane's through way that meets a road straight away (see ThroughShortest), or turns back on the road it carries on
				// from by more than two roads alone at a place may join at (CornerTurn), is not built at all: the routed one may set off
				// anywhere within 120 degrees, and some went straight back beside their own lane, a V with ground in its crotch (Farm 16,
				// Farm 83).
				if (fromStart && s == 0 && kind == RoadKind.Lane && (road.S[road.Count - 1] < ThroughShortest || TurnsBack(road, ax, az)))
				{
					return made;
				}
				pins.Add((0, double.IsNaN(pinStart) ? WorldGen.Base(road.X[0], road.Z[0]) : pinStart));
				for (int i = 1; s == 0 && i < road.Count - 1 && road.S[i] <= level; i++)
				{
					pins.Add((i, pins[0].y));
				}
				pins.Add((road.Count - 1, double.IsNaN(pinEnd) ? WorldGen.Base(road.X[road.Count - 1], road.Z[road.Count - 1]) : pinEnd));
				Add(road, pins);
				// The cells it was routed through are on it too, though its smoothed line may run through their neighbours: a later
				// route through them follows it, instead of building the same stretch again on top of it.
				for (int c = s; c <= e; c++)
				{
					router.Mark(path[c], kind);
				}
				made.Add(road);
			}
			return made;
		}

		/// <summary>
		/// A lane's end that runs in alongside the road it ends on, cut back to where it first comes close and taken square onto that road
		/// from there. A link routed to a farm reached the farm's own lane a cell out and ran beside it, a lane's width of grass between,
		/// all the way to the farmyard (77 road ends lay beside another road; the lane graph's lines ran over the grass between them).
		/// The line's last point is the end; <paramref name="pin"/>, the end's height, is set when it moves. Where two roads meet at the
		/// end (another lane's end on a lane passing through), each is looked at: the one the line was snapped to there was the lane
		/// ending, not the farm's lane it ran beside (Farm 88's yard).
		/// </summary>
		private static List<(double x, double z)> Unbeside(List<(double x, double z)> line, double half, ref double pin)
		{
			int last = line.Count - 1;
			if (last < 4 || !segments.Snap(line[last].x, line[last].z, 4.0, -1, out double _, out double _, out double _) || segments.Hit < 0)
			{
				return line;
			}
			int first = segments.Hit;
			List<(double x, double z)> cut = Unbeside(line, half, first, ref pin);
			if (cut == line && segments.Snap(line[last].x, line[last].z, 4.0, first, out double _, out double _, out double _) && segments.Hit >= 0)
			{
				cut = Unbeside(line, half, segments.Hit, ref pin);
			}
			return cut;
		}

		/// <summary>The line's end cut back from beside road <paramref name="on"/> (see the other overload), or the line itself.</summary>
		private static List<(double x, double z)> Unbeside(List<(double x, double z)> line, double half, int on, ref double pin)
		{
			int last = line.Count - 1;
			Road road = Roads[on];
			if (Unpaved(road.Kind) || road.Kind >= RoadKind.Rally)
			{
				return line;
			}
			double reach = road.Half + half + BesideGap;
			int m = last;
			while (m > 2 && segments.Nearest(on, line[m - 1].x, line[m - 1].z, reach, out double _, out int _, out double _))
			{
				m--;
			}
			double run = 0.0;
			for (int i = m; i < last; i++)
			{
				double dx = line[i + 1].x - line[i].x, dz = line[i + 1].z - line[i].z;
				run += Math.Sqrt(dx * dx + dz * dz);
			}
			// Coming in square, a lane is within reach for about the reach itself; a run much longer than that lies alongside.
			if (run < reach * 1.6 + 10.0 || !segments.Nearest(on, line[m].x, line[m].z, reach + 1.0, out double _, out int k, out double t))
			{
				return line;
			}
			List<(double x, double z)> cut = line.GetRange(0, m + 1);
			cut.Add((road.X[k] + (road.X[k + 1] - road.X[k]) * t, road.Z[k] + (road.Z[k + 1] - road.Z[k]) * t));
			pin = road.Y[k] + (road.Y[k + 1] - road.Y[k]) * t;
			return cut;
		}

		/// <summary>
		/// A routed line that runs past its end and turns back to it, cut where it passes the end nearest and taken straight there. The
		/// route's last cell's middle lies beyond the end, so the smoothed line went on past and hooked back: the main road into Kestrel
		/// overshot its end by 15 units and came into the junction sideways, its rounded end over the ground beyond. The line's last
		/// point is the end.
		/// </summary>
		private static List<(double x, double z)> Unhook(List<(double x, double z)> line)
		{
			int last = line.Count - 1;
			if (last < 6)
			{
				return line;
			}
			(double ex, double ez) = line[last];
			// The first point within reach of the end after which the line heads away from it.
			int m = -1;
			for (int i = last - 1; i >= 1; i--)
			{
				double dx = line[i].x - ex, dz = line[i].z - ez;
				if (dx * dx + dz * dz > HookReach * HookReach * 4.0)
				{
					break;
				}
				double tx = line[i + 1].x - line[i].x, tz = line[i + 1].z - line[i].z;
				if (tx * (ex - line[i].x) + tz * (ez - line[i].z) < 0.0)
				{
					m = i;
				}
			}
			if (m < 0)
			{
				return line;
			}
			// Back from there while the way straight to the end turns more than 20 degrees off the line coming in (a hub takes a sharper
			// turn near a road's end for a hook too, and starts its arm back before it).
			while (m > 1)
			{
				double ix = line[m].x - line[m - 1].x, iz = line[m].z - line[m - 1].z, ox = ex - line[m].x, oz = ez - line[m].z;
				double il = Math.Sqrt(ix * ix + iz * iz), ol = Math.Sqrt(ox * ox + oz * oz);
				double dx = line[m - 1].x - ex, dz = line[m - 1].z - ez;
				if (il <= 0.0 || ol <= 0.0 || (ix * ox + iz * oz) / (il * ol) > 0.9397 || dx * dx + dz * dz > HookReach * HookReach * 4.0)
				{
					break;
				}
				m--;
			}
			// Eased into the end from 40 or more back, leaving along the line (a quadratic whose handle lies along it): taken straight
			// there, the line kinked up to 20 degrees where it was cut, and a road meeting it at the kink left a sliver of ground in its
			// mouth (Kestrel's main road, where the Harrow road meets it).
			int a = m;
			while (a > 1 && Dist(line[a], (ex, ez)) < UnhookEase)
			{
				a--;
			}
			(double x, double z) A = line[a];
			Unit(A.x - line[a - 1].x, A.z - line[a - 1].z, out double hx, out double hz);
			double reachE = Dist(A, (ex, ez));
			double cx = A.x + hx * reachE * 0.5, cz = A.z + hz * reachE * 0.5;
			List<(double x, double z)> cut = line.GetRange(0, a + 1);
			for (int q = 1; q <= 16; q++)
			{
				double t = q / 16.0, u = 1.0 - t;
				cut.Add((u * u * A.x + 2.0 * u * t * cx + t * t * ex, u * u * A.z + 2.0 * u * t * cz + t * t * ez));
			}
			return Lines.Resample(cut, Step);
		}

		/// <summary>How far back from its end an unhooked line starts to bend round to it (<see cref="Unhook"/>).</summary>
		private const double UnhookEase = 40.0;

		/// <summary>How near a line must pass its end for the rest of it to count as a hook back to it.</summary>
		private const double HookReach = 20.0;

		/// <summary>
		/// A routed lane's end on a road at a slant brought round to meet it square (<see cref="SquareEnd"/>, as walked roads and town
		/// streets are), where that can be done without crossing another road; left as it was where it can't (never made a dead end).
		/// Lanes meeting at 25 degrees left a sliver of ground in the acute corner of the mouth, and right turns into them ran over it
		/// and the verge. The line's last point is the end; <paramref name="pin"/>, its height, is set when it moves.
		/// </summary>
		private static List<(double x, double z)> Squared(List<(double x, double z)> line, ref double pin)
		{
			int last = line.Count - 1;
			if (last < 4 || !segments.Snap(line[last].x, line[last].z, 4.0, -1, out double _, out double _, out double py) || segments.Hit < 0)
			{
				return line;
			}
			Road road = Roads[segments.Hit];
			if (Unpaved(road.Kind) || road.Kind >= RoadKind.Rally || EndsAt(road, line[last].x, line[last].z))
			{
				return line;
			}
			List<(double x, double z)> pts = new List<(double x, double z)>(line);
			End end = new End { Road = segments.Hit, X = line[last].x, Z = line[last].z, Y = double.IsNaN(pin) ? py : pin };
			SquareEnd(pts, ref end);
			if (end.Road < 0)
			{
				return line;
			}
			pin = end.Y;
			return Lines.Resample(pts, Step);
		}

		/// <summary>
		/// A line whose last stretch (where its mouth or joint is drawn: half its width, the flare and its length) kinks more than 45
		/// degrees, its tail from about 40 back replaced by a smooth curve to the same end. An end moved onto another road's end after
		/// routing (<see cref="ToEnd"/>) kinked a lane 60 degrees 24 from its end, so it could not join the street it carries on into
		/// (<see cref="Hooked"/>) and the corner between them was ground (Ivybridge). The line's last point is the end.
		/// </summary>
		private static List<(double x, double z)> Faired(List<(double x, double z)> line, double half)
		{
			int last = line.Count - 1;
			if (last < 8)
			{
				return line;
			}
			double reach = half + Flare + FlareLength + Step;
			Unit(line[last].x - line[last - 1].x, line[last].z - line[last - 1].z, out double lx, out double lz);
			bool kinked = false;
			double back = 0.0;
			for (int i = last - 1; i >= 1 && back < reach; i--)
			{
				back += Math.Sqrt((line[i + 1].x - line[i].x) * (line[i + 1].x - line[i].x) + (line[i + 1].z - line[i].z) * (line[i + 1].z - line[i].z));
				Unit(line[i].x - line[i - 1].x, line[i].z - line[i - 1].z, out double px, out double pz);
				kinked |= px * lx + pz * lz < 0.7071;
			}
			if (!kinked)
			{
				return line;
			}
			// From the point about FairBack back, leaving along the line there, arriving along the chord.
			int p = last;
			back = 0.0;
			while (p > 1 && back < FairBack)
			{
				back += Math.Sqrt((line[p].x - line[p - 1].x) * (line[p].x - line[p - 1].x) + (line[p].z - line[p - 1].z) * (line[p].z - line[p - 1].z));
				p--;
			}
			(double x, double z) a = line[p], e = line[last];
			Unit(a.x - line[p - 1].x, a.z - line[p - 1].z, out double hx, out double hz);
			double dist = Math.Sqrt((e.x - a.x) * (e.x - a.x) + (e.z - a.z) * (e.z - a.z));
			Unit(e.x - a.x, e.z - a.z, out double cx, out double cz);
			double c1x = a.x + hx * dist * 0.4, c1z = a.z + hz * dist * 0.4, c2x = e.x - cx * dist * 0.3, c2z = e.z - cz * dist * 0.3;
			List<(double x, double z)> faired = line.GetRange(0, p + 1);
			for (int m = 1; m <= 12; m++)
			{
				double t = m / 12.0, u = 1.0 - t;
				faired.Add((u * u * u * a.x + 3.0 * u * u * t * c1x + 3.0 * u * t * t * c2x + t * t * t * e.x, u * u * u * a.z + 3.0 * u * u * t * c1z + 3.0 * u * t * t * c2z + t * t * t * e.z));
			}
			return Lines.Resample(faired, Step);
		}

		/// <summary>How far back from its end a kinked line is faired (<see cref="Faired"/>).</summary>
		private const double FairBack = 96.0;

		/// <summary>How far beyond both roads' edges a lane's end still counts as alongside the road it ends on.</summary>
		private const double BesideGap = 10.0;

		/// <summary>
		/// Whether (x, z) is at a T between roads a and b (one ends there on the other, which carries on: <see cref="Segments.Tee"/>), and
		/// if so whether a is the one drawn over the other there. For the tools, which otherwise take the bigger road as on top.
		/// </summary>
		internal static bool TeeOver(int a, int b, double x, double z, out bool aOver)
		{
			aOver = false;
			Road road = Roads[a];
			if (!segments.Nearest(a, x, z, road.Half + 2.0, out double _, out int k, out double t) || !Segments.TeeAt(road, k, t, b, x, z, out bool ends))
			{
				return false;
			}
			aOver = !ends;
			return true;
		}

		/// <summary>Whether a road setting off from another road's end at (x, z) turns back from that road's way by more than <see cref="CornerTurn"/>.</summary>
		private static bool TurnsBack(Road made, double x, double z)
		{
			Unit(made.X[2] - made.X[0], made.Z[2] - made.Z[0], out double mx, out double mz);
			foreach (int o in segments.RoadsNear(x, z, 4.0))
			{
				Road road = Roads[o];
				foreach ((int k, int nk) in new[] { (0, 2), (road.Count - 1, road.Count - 3) })
				{
					if (road.Count < 3 || Math.Abs(road.X[k] - x) + Math.Abs(road.Z[k] - z) > 1.0)
					{
						continue;
					}
					// Its way out of that end against the new road's way on.
					Unit(road.X[k] - road.X[nk], road.Z[k] - road.Z[nk], out double ox, out double oz);
					if (ox * mx + oz * mz < CornerTurn)
					{
						return true;
					}
				}
			}
			return false;
		}

		/// <summary>Whether one of the road's ends is within a unit of (x, z).</summary>
		private static bool EndsAt(Road road, double x, double z)
		{
			int last = road.Count - 1;
			return Math.Abs(road.X[0] - x) + Math.Abs(road.Z[0] - z) < 1.0 || Math.Abs(road.X[last] - x) + Math.Abs(road.Z[last] - z) < 1.0;
		}

		/// <summary>
		/// How far a routed stretch's end looks for the road whose cell it reached when that road is not within the usual reach. A road's
		/// cells are the ones it was routed through, but its smoothed line can run well off them (the trunk's by up to about 270 units),
		/// so the end found nothing, stopped in the fields a cell short, and Westhaven's only road out (its link to the trunk) and the
		/// main road from Millbrook to the north edge were dead ends.
		/// </summary>
		private const double FarJoin = 320.0;

		/// <summary>The nearest road to a routed stretch's end within <paramref name="reach"/>, else within <see cref="FarJoin"/>.</summary>
		private static bool SnapJoin(double x, double z, double reach, out double px, out double pz, out double py)
		{
			return segments.Snap(x, z, reach, -1, out px, out pz, out py) || segments.Snap(x, z, FarJoin, -1, out px, out pz, out py);
		}

		/// <summary>A back road's end that lands this near another road's end goes to that end (see <see cref="ToEnd"/>).</summary>
		private const double EndSnap = 40.0;

		/// <summary>
		/// A lane's (or smaller road's) end snapped onto the road last hit (<see cref="Segments.Snap"/>) at (x, z): if that is within
		/// <see cref="EndSnap"/> of the hit road's own end, it goes to that end, at its height. A link routed to a farm met the farm's
		/// lane a few units short of the farm (the nearest point to a router cell's middle), leaving a stub of lane beyond it, a dead
		/// end at every such farm; now the two meet end to end there.
		/// </summary>
		private static void ToEnd(RoadKind kind, ref double x, ref double z, ref double y)
		{
			if (kind < RoadKind.Lane || segments.Hit < 0)
			{
				return;
			}
			Road hit = Roads[segments.Hit];
			if (hit.Kind < RoadKind.Lane || hit.Kind >= RoadKind.Rally)
			{
				return;
			}
			foreach (int k in new[] { 0, hit.Count - 1 })
			{
				double dx = hit.X[k] - x, dz = hit.Z[k] - z;
				if (dx * dx + dz * dz < EndSnap * EndSnap)
				{
					x = hit.X[k];
					z = hit.Z[k];
					y = hit.Y[k];
					return;
				}
			}
		}

		/// <summary>Gives a new road its height (pins at its ends and where it crosses roads), its bridges, and adds it to the network.</summary>
		private static void Add(Road road, List<(int idx, double y)> pins)
		{
			Class cl = Classes[(int)road.Kind];
			segments.Crossings(road, pins);
			Profile(road, cl.Grade, cl.Window, pins);
			Bridges(road, cl.Grade);
			Seat(road, cl.Grade);
			Roads.Add(road);
			segments.Add(Roads.Count - 1, road);
			router.Mark(road);
		}

		private static Road Make(RoadKind kind, string name, List<(double x, double z)> points)
		{
			int n = points.Count;
			Road road = new Road { Kind = kind, Name = name, Half = HalfOf(kind), X = new double[n], Z = new double[n], Y = new double[n], S = new double[n], Bridge = new bool[n], Over = new bool[n] };
			for (int i = 0; i < n; i++)
			{
				road.X[i] = points[i].x;
				road.Z[i] = points[i].z;
			}
			Lengths(road);
			return road;
		}

		private static void Lengths(Road road)
		{
			road.S[0] = 0.0;
			for (int i = 1; i < road.Count; i++)
			{
				double dx = road.X[i] - road.X[i - 1];
				double dz = road.Z[i] - road.Z[i - 1];
				road.S[i] = road.S[i - 1] + Math.Sqrt(dx * dx + dz * dz);
			}
		}

		/// <summary>
		/// Grid path to curve: every <paramref name="keep"/>th point (and the ends), rounded off by Chaikin's corner cutting
		/// <paramref name="rounds"/> times, then resampled every <see cref="Step"/> units.
		/// </summary>
		private static List<(double x, double z)> Smooth(List<(double x, double z)> path, int keep, int rounds)
		{
			List<(double x, double z)> pts = new List<(double x, double z)> { path[0] };
			for (int i = keep; i < path.Count - 1; i += keep)
			{
				pts.Add(path[i]);
			}
			pts.Add(path[path.Count - 1]);
			for (int r = 0; r < rounds; r++)
			{
				List<(double x, double z)> next = new List<(double x, double z)> { pts[0] };
				for (int i = 0; i + 1 < pts.Count; i++)
				{
					(double x0, double z0) = pts[i];
					(double x1, double z1) = pts[i + 1];
					next.Add((x0 * 0.75 + x1 * 0.25, z0 * 0.75 + z1 * 0.25));
					next.Add((x0 * 0.25 + x1 * 0.75, z0 * 0.25 + z1 * 0.75));
				}
				next.Add(pts[pts.Count - 1]);
				pts = next;
			}
			return Lines.Resample(pts, Step);
		}

		private static readonly ulong SaltWobble = Noise.Mix(WorldGen.Seed + 303);

		/// <summary>
		/// Small roads wander: each point pushed sideways by slow noise along the road (country lanes follow old field edges and kinks;
		/// a main road barely, the trunk not at all), fading to nothing at the ends so junctions stay exactly where they are.
		/// </summary>
		private static List<(double x, double z)> Wobble(List<(double x, double z)> line, RoadKind kind)
		{
			double amount = kind == RoadKind.Lane ? 22.0 : kind == RoadKind.Secondary ? 12.0 : kind == RoadKind.Primary ? 5.0 : 0.0;
			int n = line.Count;
			if (amount <= 0.0 || n < 8)
			{
				return line;
			}
			List<(double x, double z)> bent = new List<(double x, double z)>(n);
			double key = line[0].x * 0.37 + line[0].z * 0.61;
			for (int i = 0; i < n; i++)
			{
				int a = Math.Max(0, i - 1), b = Math.Min(n - 1, i + 1);
				double tx = line[b].x - line[a].x, tz = line[b].z - line[a].z;
				double len = Math.Sqrt(tx * tx + tz * tz);
				double fade = Math.Min(1.0, Math.Min(i, n - 1 - i) / 12.0);
				double push = Noise.Fbm(SaltWobble, i * Step, key, 180.0, 2, 0.5) * amount * fade;
				bent.Add(len > 0.0 ? (line[i].x - tz / len * push, line[i].z + tx / len * push) : line[i]);
			}
			return Lines.Resample(bent, Step);
		}

		/// <summary>
		/// The road's heights: the land under it averaged over <paramref name="window"/> samples each way (so it rides over bumps and
		/// through small dips), moved to meet each pin exactly (a straight-line correction between pins), then held to
		/// <paramref name="grade"/> by passes along the road in both directions.
		/// </summary>
		private static void Profile(Road road, double grade, int window, List<(int idx, double y)> pins)
		{
			int n = road.Count;
			double[] raw = new double[n + 1];
			for (int i = 0; i < n; i++)
			{
				raw[i + 1] = raw[i] + WorldGen.Base(road.X[i], road.Z[i]);
			}
			double[] y = road.Y;
			for (int i = 0; i < n; i++)
			{
				int a = Math.Max(0, i - window);
				int b = Math.Min(n - 1, i + window);
				y[i] = (raw[b + 1] - raw[a]) / (b - a + 1);
			}
			for (int round = 0; round < 3; round++)
			{
				Pin(y, pins);
				Hold(road, grade, 0, n - 1);
			}
			Pin(y, pins);
			Dry(road, grade);
		}

		/// <summary>How far a road's line is kept above any water surface drawn over its paving.</summary>
		private const double DryClear = 1.0;

		/// <summary>
		/// Keeps the road out of the water: a lake's or the sea's surface is drawn flat over its cells and the cells round them (so its
		/// edge hides under the shore), and on low land by the coast a road following the land ran up to 4 under it, the water drawn over
		/// the paving. Each sample is raised to <see cref="DryClear"/> over the highest water drawn across its paving, with ramps at the
		/// grade either side (the most of two profiles held to the grade is held to it too), so the road runs on a low embankment.
		/// </summary>
		private static void Dry(Road road, double grade)
		{
			int n = road.Count;
			double[] floor = DryFloor(road);
			bool any = false;
			for (int i = 0; i < n; i++)
			{
				any |= floor[i] > road.Y[i];
			}
			if (!any)
			{
				return;
			}
			for (int i = 1; i < n; i++)
			{
				floor[i] = Math.Max(floor[i], floor[i - 1] - grade * (road.S[i] - road.S[i - 1]));
			}
			for (int i = n - 2; i >= 0; i--)
			{
				floor[i] = Math.Max(floor[i], floor[i + 1] - grade * (road.S[i + 1] - road.S[i]));
			}
			for (int i = 0; i < n; i++)
			{
				road.Y[i] = Math.Max(road.Y[i], floor[i]);
			}
		}

		/// <summary>
		/// The least height each sample of the road may have to stay <see cref="DryClear"/> over the highest water drawn across its
		/// paving (<see cref="Dry"/>), or double.MinValue where no water is drawn there.
		/// </summary>
		private static double[] DryFloor(Road road)
		{
			int n = road.Count;
			double[] floor = new double[n];
			for (int i = 0; i < n; i++)
			{
				floor[i] = double.MinValue;
				Side(road, i, out double sx, out double sz);
				foreach (double f in new[] { -1.0, 0.0, 1.0 })
				{
					double w = Rivers.DrawnWater(road.X[i] + sx * road.Half * f, road.Z[i] + sz * road.Half * f);
					if (!double.IsNaN(w) && w + DryClear > floor[i])
					{
						floor[i] = w + DryClear;
					}
				}
			}
			return floor;
		}

		/// <summary>
		/// How stiffly <see cref="Round"/> bends the trunk's profile, against how closely it keeps to the heights it had (samples 8
		/// apart): enough that a change from level to the full 5% is spread over about 400 units (120 m), as a vertical curve.
		/// </summary>
		private const double RoundStiffness = 40000.0;

		/// <summary>How far in from each end the trunk's way into its tunnel stays level: the wrap loads that much of the far end's
		/// ground (<see cref="Wrap.Preload"/>) and puts the car on it at the road's height there.</summary>
		private const double RoundKeepEnds = 700.0;

		/// <summary>
		/// Rounds off the trunk's profile into vertical curves. Every height step (<see cref="Hold"/>, <see cref="Dry"/>, the ways
		/// into the tunnels) leaves a plain corner where the grade changes, from level to 5% between two samples 8 apart,
		/// and at speed each one threw the car up or dropped it like a ramp. The heights are fitted afresh, as close to the old ones as
		/// they can be while bending little (least squares on the heights and their second differences, solved directly as a banded
		/// system), with the outer <see cref="RoundKeepEnds"/> of each end and any bridge deck held where they are, and no sample let under its water floor (<see cref="DryFloor"/>: those that would
		/// be are held on it and the fit made again). Done before any other road is built, so the roads meeting the trunk are seated on
		/// its rounded heights, and its ground follows.
		/// </summary>
		private static void Round(Road road)
		{
			int n = road.Count;
			if (n < 5)
			{
				return;
			}
			double[] old = (double[])road.Y.Clone();
			double[] floor = DryFloor(road);
			bool[] held = new bool[n];
			int keep = (int)(RoundKeepEnds / Step);
			for (int i = 0; i < n; i++)
			{
				held[i] = i <= keep || i >= n - 1 - keep || road.Bridge[i] || road.Over[i];
			}
			double[] value = (double[])old.Clone();
			double[] y = new double[n];
			for (int pass = 0; pass < 40; pass++)
			{
				Fit(old, held, value, RoundStiffness, y);
				bool under = false;
				for (int i = 0; i < n; i++)
				{
					if (!held[i] && y[i] < floor[i] - 1e-6)
					{
						held[i] = true;
						value[i] = floor[i];
						under = true;
					}
				}
				if (!under)
				{
					break;
				}
			}
			Array.Copy(y, road.Y, n);
		}

		/// <summary>
		/// Least squares on heights: the <paramref name="y"/> minimising the sum of (y - <paramref name="target"/>)² plus
		/// <paramref name="stiffness"/> times the sum of second differences squared, the <paramref name="held"/> samples fixed at
		/// <paramref name="value"/>. The normal equations are symmetric and five-banded; the held samples are moved to the right-hand
		/// side, which keeps them so, and the rest solved by a banded LDLᵀ. Plain arithmetic, so every machine gets the same heights.
		/// </summary>
		private static void Fit(double[] target, bool[] held, double[] value, double stiffness, double[] y)
		{
			int n = target.Length;
			double[] d0 = new double[n], d1 = new double[n], d2 = new double[n], rhs = new double[n];
			for (int i = 0; i < n; i++)
			{
				d0[i] = 1.0;
				rhs[i] = target[i];
			}
			// Each second difference (i-1, i, i+1) with weights (1, -2, 1) adds stiffness * w_a * w_b to the matrix at (a, b).
			for (int k = 1; k + 1 < n; k++)
			{
				d0[k - 1] += stiffness;
				d0[k] += 4.0 * stiffness;
				d0[k + 1] += stiffness;
				d1[k - 1] -= 2.0 * stiffness;
				d1[k] -= 2.0 * stiffness;
				d2[k - 1] += stiffness;
			}
			// Held samples: their columns to the right-hand side, their rows the identity.
			for (int j = 0; j < n; j++)
			{
				if (!held[j])
				{
					continue;
				}
				double v = value[j];
				if (j - 2 >= 0 && !held[j - 2]) rhs[j - 2] -= d2[j - 2] * v;
				if (j - 1 >= 0 && !held[j - 1]) rhs[j - 1] -= d1[j - 1] * v;
				if (j + 1 < n && !held[j + 1]) rhs[j + 1] -= d1[j] * v;
				if (j + 2 < n && !held[j + 2]) rhs[j + 2] -= d2[j] * v;
				d0[j] = 1.0;
				rhs[j] = v;
				if (j - 2 >= 0) d2[j - 2] = 0.0;
				if (j - 1 >= 0) d1[j - 1] = 0.0;
				d1[j] = 0.0;
				d2[j] = 0.0;
			}
			// LDLᵀ with L unit lower triangular, two bands: l1[i] = L[i+1][i], l2[i] = L[i+2][i].
			double[] dd = new double[n], l1 = new double[n], l2 = new double[n];
			for (int i = 0; i < n; i++)
			{
				double d = d0[i];
				if (i >= 1) d -= l1[i - 1] * l1[i - 1] * dd[i - 1];
				if (i >= 2) d -= l2[i - 2] * l2[i - 2] * dd[i - 2];
				dd[i] = d;
				if (i + 1 < n)
				{
					double e = d1[i];
					if (i >= 1) e -= l2[i - 1] * l1[i - 1] * dd[i - 1];
					l1[i] = e / d;
				}
				if (i + 2 < n)
				{
					l2[i] = d2[i] / d;
				}
			}
			for (int i = 0; i < n; i++)
			{
				double v = rhs[i];
				if (i >= 1) v -= l1[i - 1] * y[i - 1];
				if (i >= 2) v -= l2[i - 2] * y[i - 2];
				y[i] = v;
			}
			for (int i = 0; i < n; i++)
			{
				y[i] /= dd[i];
			}
			for (int i = n - 1; i >= 0; i--)
			{
				double v = y[i];
				if (i + 1 < n) v -= l1[i] * y[i + 1];
				if (i + 2 < n) v -= l2[i] * y[i + 2];
				y[i] = v;
			}
		}

		/// <summary>
		/// Holds the road's heights from sample <paramref name="a"/> to <paramref name="b"/> to <paramref name="grade"/>, both ways, by
		/// each segment's real length (the last one of a road can be much shorter than the rest). Bridge decks stay where they are and
		/// the road ramps up to them: holding them too pulled a deck that stood above its approaches down towards the water.
		/// </summary>
		private static void Hold(Road road, double grade, int a, int b)
		{
			double[] y = road.Y;
			for (int i = a + 1; i <= b; i++)
			{
				if (!road.Over[i])
				{
					double rise = grade * (road.S[i] - road.S[i - 1]);
					y[i] = Math.Max(y[i - 1] - rise, Math.Min(y[i - 1] + rise, y[i]));
				}
			}
			for (int i = b - 1; i >= a; i--)
			{
				if (!road.Over[i])
				{
					double rise = grade * (road.S[i + 1] - road.S[i]);
					y[i] = Math.Max(y[i + 1] - rise, Math.Min(y[i + 1] + rise, y[i]));
				}
			}
		}

		/// <summary>Moves the heights by a straight-line correction between pins so each pinned sample is exactly at its pin.</summary>
		private static void Pin(double[] y, List<(int idx, double y)> pins)
		{
			for (int p = 0; p + 1 < pins.Count; p++)
			{
				(int i0, double y0) = pins[p];
				(int i1, double y1) = pins[p + 1];
				double d0 = y0 - y[i0];
				double d1 = y1 - y[i1];
				for (int i = i0; i <= i1; i++)
				{
					double t = i1 > i0 ? (double)(i - i0) / (i1 - i0) : 0.0;
					y[i] += d0 + (d1 - d0) * t;
				}
			}
		}

		/// <summary>
		/// Where the new road runs on a road already built (its first and last few samples at a junction, a crossing), it takes that road's
		/// height there, so it neither pokes up through the other's paving nor sinks under it; then its grade runs on from the edge of the
		/// paving. (Pinning only the junction point is not enough: across a 66-wide trunk road a lane at 11% would climb 3 or more.)
		/// A bridge's deck is never lowered here, and stays where it is while the rest is held to the grade.
		/// </summary>
		private static void Seat(Road road, double grade)
		{
			int n = road.Count;
			bool[] seated = new bool[n];
			bool any = false;
			for (int i = 0; i < n; i++)
			{
				seated[i] = road.Over[i];
				if (segments.Under(road.X[i], road.Z[i], 1.5, out double y) && !(road.Over[i] && y < road.Y[i]))
				{
					road.Y[i] = y;
					seated[i] = true;
					any = true;
				}
			}
			if (!any)
			{
				return;
			}
			// Hold the rest to the grade away from the seated samples, which stay as they are.
			for (int round = 0; round < 2; round++)
			{
				for (int i = 1; i < n; i++)
				{
					if (!seated[i])
					{
						double rise = grade * (road.S[i] - road.S[i - 1]);
						road.Y[i] = Math.Max(road.Y[i - 1] - rise, Math.Min(road.Y[i - 1] + rise, road.Y[i]));
					}
				}
				for (int i = n - 2; i >= 0; i--)
				{
					if (!seated[i])
					{
						double rise = grade * (road.S[i + 1] - road.S[i]);
						road.Y[i] = Math.Max(road.Y[i + 1] - rise, Math.Min(road.Y[i + 1] + rise, road.Y[i]));
					}
				}
			}
		}

		/// <summary>
		/// Bridges: wherever the road's paving would be over a river's water, it is carried on a deck clear of the water (5 units, more
		/// for a wide road) from a little before the water to a little after it (the deck's ends over the banks may already ramp down),
		/// with ramps up to it at the road's grade, and the ground
		/// under the deck is left alone so the river runs under it. Crossings are found by intersecting the road's line with the rivers'
		/// lines, so a narrow stream is never stepped over between two samples (8 apart) as it was when only the samples were tested;
		/// each span reaches across the water at the angle the road crosses it, to the paving's far corners. Samples whose paving reaches
		/// a channel (a road running along a river) are on the deck too. Farm tracks stop short of water and have no deck.
		/// </summary>
		private static void Bridges(Road road, double grade)
		{
			if (Unpaved(road.Kind))
			{
				return;
			}
			int n = road.Count;
			List<(double s0, double s1, double w)> spans = new List<(double, double, double)>();
			List<(double s0, double s1)> wet = new List<(double, double)>();
			List<(double t, double w, double half, double sin)> found = new List<(double, double, double, double)>();
			for (int i = 0; i + 1 < n; i++)
			{
				Rivers.Crossings(road.X[i], road.Z[i], road.X[i + 1], road.Z[i + 1], found);
				foreach ((double t, double w, double half, double sin) in found)
				{
					double s = road.S[i] + (road.S[i + 1] - road.S[i]) * t;
					// Along the road, the water (drawn 2 past the channel) is half / sin each way of the crossing, and the paving's corners
					// reach Half / tan further at a slant. Near alongside, the samples' own test below takes over.
					double sn = Math.Max(0.3, sin);
					double slant = road.Half * Math.Sqrt(1.0 - sn * sn) / sn;
					double reach = (half + 2.0 + Abutment) / sn + slant;
					spans.Add((s - reach, s + reach, w));
					wet.Add((s - (half + 2.0) / sn - slant, s + (half + 2.0) / sn + slant));
				}
			}
			for (int i = 0; i < n; i++)
			{
				if (Rivers.Channel(road.X[i], road.Z[i], road.Half + 2.0, out double level))
				{
					spans.Add((road.S[i] - Abutment - Step, road.S[i] + Abutment + Step, level));
					wet.Add((road.S[i] - Step, road.S[i] + Step));
				}
			}
			if (spans.Count == 0)
			{
				return;
			}
			spans.Sort((p, q) => p.s0 != q.s0 ? p.s0.CompareTo(q.s0) : p.s1 != q.s1 ? p.s1.CompareTo(q.s1) : p.w.CompareTo(q.w));
			int k = 0;
			while (k < spans.Count)
			{
				(double s0, double s1, double top) = spans[k++];
				// Spans closer than two samples are one bridge.
				while (k < spans.Count && spans[k].s0 < s1 + 2.0 * Step)
				{
					s1 = Math.Max(s1, spans[k].s1);
					top = Math.Max(top, spans[k].w);
					k++;
				}
				int a = 0, b = n - 1;
				while (a + 1 < n && road.S[a + 1] <= s0)
				{
					a++;
				}
				while (b - 1 >= 0 && road.S[b - 1] >= s1)
				{
					b--;
				}
				if (b < a)
				{
					continue;
				}
				double deck = Math.Max(top + DeckClear + road.Half * 0.05, Math.Max(road.Y[a], road.Y[b]));
				for (int j = a; j <= b; j++)
				{
					road.Y[j] = deck;
					road.Bridge[j] = true;
					foreach ((double w0, double w1) in wet)
					{
						road.Over[j] |= road.S[j] >= w0 && road.S[j] <= w1;
					}
				}
			}
			Hold(road, grade, 0, n - 1);
		}

		// ---- junctions ----------------------------------------------------------------------------------------------

		/// <summary>
		/// A stretch of a road that is not drawn because it lies on a road drawn over it (a bigger road, or one of its own class built
		/// before it): where it ends on that road, or crosses it. Its centre line is on the other road from <see cref="C0"/> to
		/// <see cref="C1"/> (distances along the road); its left edge is cut from <see cref="L0"/> to <see cref="L1"/>, its right edge
		/// from <see cref="R0"/> to <see cref="R1"/>, each where it meets the other road's edge, so the cut runs along that edge. A gap
		/// at the road's start begins before 0, one at its end runs past its length.
		/// </summary>
		internal sealed class Gap
		{
			public double C0;
			public double C1;
			public double L0;
			public double L1;
			public double R0;
			public double R1;
			/// <summary>An arm's end cut where a hub's plate takes over (<see cref="Hub"/>): no mouth, and its ground and lookups stay as the road's.</summary>
			public bool Hub;
		}

		/// <summary>
		/// A farm track's, footpath's or drive's end on another such ribbon takes that ribbon's slope across its own width, fading out
		/// over <see cref="UnpavedMouth"/> behind: ribbons are drawn flat across, and a footpath meeting a track that climbs 1 in 10
		/// had its uphill edge 0.14 under the track's bed (-7226, 3381). Paved mouths get their cross-fall from their cut (Level).
		/// </summary>
		private static void UnpavedMouths()
		{
			for (int r = 0; r < Roads.Count; r++)
			{
				Road road = Roads[r];
				if (!Unpaved(road.Kind) || road.Kind >= RoadKind.Rally || road.Count < 3)
				{
					continue;
				}
				for (int end = 0; end < 2; end++)
				{
					int k = end == 0 ? 0 : road.Count - 1;
					// (Not where it carries on into another road end to end: the two keep one edge.)
					if ((end == 0 ? road.Joined0 : road.Joined1) || !segments.Snap(road.X[k], road.Z[k], 1.0, r, out double _, out double _, out double _) || segments.Hit < 0)
					{
						continue;
					}
					int on = segments.Hit;
					Road other = Roads[on];
					if (!Unpaved(other.Kind) || other.Kind >= RoadKind.Rally || EndsAt(other, road.X[k], road.Z[k]) || !segments.Nearest(on, road.X[k], road.Z[k], 2.0, out double _, out int seg, out double _))
					{
						continue;
					}
					double ds = other.S[seg + 1] - other.S[seg];
					if (ds <= 1e-9)
					{
						continue;
					}
					double grade = (other.Y[seg + 1] - other.Y[seg]) / ds;
					double ox = (other.X[seg + 1] - other.X[seg]) / ds, oz = (other.Z[seg + 1] - other.Z[seg]) / ds;
					Side(road, k, out double sx, out double sz);
					double tilt = grade * (sx * ox + sz * oz);
					for (int j = 0; j < road.Count; j++)
					{
						int at = end == 0 ? j : road.Count - 1 - j;
						double back = Math.Abs(road.S[at] - road.S[k]);
						if (back >= UnpavedMouth)
						{
							break;
						}
						road.Tilt[at] += tilt * (1.0 - back / UnpavedMouth);
					}
				}
			}
		}

		/// <summary>How far back from its end an unpaved road's cross-fall to the ribbon it meets fades out (<see cref="UnpavedMouths"/>).</summary>
		private const double UnpavedMouth = 24.0;

		/// <summary>
		/// Where each road (in the order built) runs onto the paving of a road that should be drawn over it, it is cut out, so the two
		/// surfaces never overlap (where they did, the one underneath could poke through: a flat road across another on a grade is
		/// higher at one edge than the other road there). Either side of the cut, the road's mouth flares out a little, and over the
		/// apron its height and its cross-fall (<see cref="Road.Tilt"/>) are brought to the other road's surface along the cut, a
		/// little under it, so the two meet flush. Crossings of two roads of one class meet the same way, the later one cut.
		/// </summary>
		private static void Junctions()
		{
			Joints();
			for (int r = 0; r < Roads.Count; r++)
			{
				Road road = Roads[r];
				road.Tilt = new double[road.Count];
				// The hill climb is in no junction: nothing crosses it, and its lane meets it end to end.
				if (Unpaved(road.Kind) || road.Kind == RoadKind.Climb || road.Count < 4)
				{
					continue;
				}
				// Samples whose paving the other road's can reach, in runs; each run holds at most one cut (or two merged).
				int n = road.Count;
				double reach = road.Half + Flare + 2.0;
				int k = 0;
				while (k < n)
				{
					if (segments.Paving(road.X[k], road.Z[k], r, road.Kind, r, -reach, out double _) < 0)
					{
						k++;
						continue;
					}
					int a = k;
					while (k < n && segments.Paving(road.X[k], road.Z[k], r, road.Kind, r, -reach, out double _) >= 0)
					{
						k++;
					}
					Cut(r, road, Math.Max(0, a - 1), Math.Min(n - 1, k));
				}
				if (road.Gaps.Count > 0)
				{
					Regrade(road);
				}
			}
			HubCuts();
		}

		/// <summary>
		/// The left-turn bays (<see cref="TurnBays"/>): where a primary road ends on another in a T, the junction the lights' rule lights
		/// (three main roads), the main road's traffic turning left into the side road gets a bay in the middle of the road, the road
		/// widened by a lane for it. Most of the cars coming that way at Kingsbridge's T (the owner's node 6) turn left there, and stood
		/// in the only lane waiting for the oncoming cars, the cars going on stuck behind them and the queue backing up through the
		/// junction behind. The bay runs back from the junction's stop line to the junction before it (or <see cref="TurnBays.Longest"/>),
		/// the widening on through that one and past the T, with tapers each end, clear of the junctions beyond. Before the junctions are
		/// cut, so the side roads' mouths meet the widened edge.
		/// </summary>
		private static void Bays()
		{
			TurnBays.Bays.Clear();
			for (int r = 0; r < Roads.Count; r++)
			{
				Road side = Roads[r];
				if (side.Kind != RoadKind.Primary || side.Count < 4)
				{
					continue;
				}
				for (int end = 0; end < 2; end++)
				{
					int ke = end == 0 ? 0 : side.Count - 1;
					double x = side.X[ke], z = side.Z[ke];
					foreach (int o in segments.RoadsNear(x, z, 40.0))
					{
						Road main = Roads[o];
						if (o == r || main.Kind != RoadKind.Primary || main.Wide > 0.0 || !segments.Nearest(o, x, z, main.Half + 3.0, out double d, out int k, out double t))
						{
							continue;
						}
						double js = main.S[k] + (main.S[k + 1] - main.S[k]) * t, length = main.S[main.Count - 1];
						double my = main.Y[k] + (main.Y[k + 1] - main.Y[k]) * t;
						// A T in the middle of the main road (not two roads meeting end to end), at one height.
						if (js < TurnBays.EndClear || js > length - TurnBays.EndClear || Math.Abs(my - side.Y[ke]) > 4.0)
						{
							continue;
						}
						// Which side of the main road the side road lies on: a point well into it.
						Locate(side, end == 0 ? Math.Min(side.S[side.Count - 1], main.Half + 25.0) : Math.Max(0.0, side.S[side.Count - 1] - main.Half - 25.0), out int i, out double f);
						double px = side.X[i] + (side.X[i + 1] - side.X[i]) * f, pz = side.Z[i] + (side.Z[i + 1] - side.Z[i]) * f;
						double tx = main.X[k + 1] - main.X[k], tz = main.Z[k + 1] - main.Z[k];
						double cross = tx * (pz - (main.Z[k] + tz * t)) - tz * (px - (main.X[k] + tx * t));
						// Only at the sites asked for.
						bool site = false;
						foreach ((double X, double Z) at in TurnBays.Sites)
						{
							site |= Math.Abs(at.X - x) < TurnBays.SiteReach && Math.Abs(at.Z - z) < TurnBays.SiteReach;
						}
						if (!site)
						{
							continue;
						}
						// Traffic keeps right: a side road left of the way the main road's distance grows is a left turn for the cars going
						// that way.
						Bay(o, r, js, cross > 0.0 ? 1 : -1);
					}
				}
			}
		}

		/// <summary>The bay on road <paramref name="o"/> for its cars going <paramref name="dir"/> turning left at <paramref name="js"/> into road <paramref name="r"/>, and the road widened for it.</summary>
		private static void Bay(int o, int r, double js, int dir)
		{
			Road main = Roads[o];
			double length = main.S[main.Count - 1];
			// The other junctions on the main road near this one, each side: where along it, and their road's half width; and the
			// second behind (past the one behind), which the widening's taper keeps clear of. The road's own ends count (it begins or
			// ends at a junction, or at nothing).
			double back = double.MaxValue, backHalf = 0.0, ahead = double.MaxValue, beyond = double.MaxValue;
			List<double> behind = new List<double>();
			double reach = TurnBays.Longest + TurnBays.Taper + 60.0;
			Locate(main, js, out int jk, out double jt);
			Centre(main, jk, jt, out double jx, out double jz);
			foreach (int q in segments.RoadsNear(jx, jz, reach))
			{
				Road other = Roads[q];
				if (q == o || q == r || other.Kind > RoadKind.Lane || other.Kind == RoadKind.Trunk || other.Count < 2)
				{
					continue;
				}
				for (int k = 0; k < other.Count; k++)
				{
					if (!segments.Nearest(o, other.X[k], other.Z[k], main.Half + other.Half + 2.0, out double d, out int mk, out double mt))
					{
						continue;
					}
					double ms = main.S[mk] + (main.S[mk + 1] - main.S[mk]) * mt;
					double my = main.Y[mk] + (main.Y[mk + 1] - main.Y[mk]) * mt;
					if (Math.Abs(my - other.Y[k]) > 4.0)
					{
						continue;
					}
					// Behind: the side the bay's cars come from.
					double along = (ms - js) * dir;
					if (along < 0.0)
					{
						behind.Add(-along);
						if (-along < back)
						{
							back = -along;
							backHalf = other.Half;
						}
					}
					else if (along > 0.0 && along < ahead)
					{
						ahead = along;
					}
				}
			}
			foreach (double d in behind)
			{
				if (d > back + backHalf + 10.0 && d < beyond)
				{
					beyond = d;
				}
			}
			beyond = Math.Min(beyond, dir > 0 ? js : length - js);
			ahead = Math.Min(ahead, dir > 0 ? length - js : js);
			Road side = Roads[r];
			// The bay: from the stop line (the side road's half width and a little, as the traffic's junction box) back to just past the
			// junction behind, or as long as the longest.
			double near = side.Half + TurnBays.StopBack;
			double far = back < double.MaxValue ? back - backHalf - TurnBays.PastJunction : TurnBays.Longest;
			far = Math.Min(far, TurnBays.Longest);
			if (far - near < TurnBays.Shortest)
			{
				return;
			}
			// The widening: full from past the junction behind (or the bay's far end) to just past the T, its tapers clear of the
			// junctions beyond.
			double fullBack = back < double.MaxValue && back - backHalf - TurnBays.PastJunction <= TurnBays.Longest ? back + backHalf + TurnBays.PastJunction : far;
			double fullAhead = side.Half + TurnBays.PastJunction;
			double taperAhead = Math.Max(TurnBays.ShortTaper, Math.Min(TurnBays.Taper, ahead - fullAhead - TurnBays.PastJunction * 2.0));
			double taperBack = Math.Max(TurnBays.ShortTaper, Math.Min(TurnBays.Taper, beyond - fullBack - TurnBays.PastJunction * 2.0));
			double a0 = js - dir * (fullBack + taperBack), a1 = js - dir * fullBack, b0 = js + dir * fullAhead, b1 = js + dir * (fullAhead + taperAhead);
			if (dir < 0)
			{
				(a0, b1) = (b1, a0);
				(a1, b0) = (b0, a1);
			}
			if (a0 < 0.0 || b1 > length)
			{
				return;
			}
			main.Wide = TurnBays.Extra;
			main.WideA0 = a0;
			main.WideA1 = a1;
			main.WideB0 = b0;
			main.WideB1 = b1;
			double s0 = js - dir * far, s1 = js - dir * near;
			TurnBays.Bays.Add(new TurnBays.Bay
			{
				Road = o, Other = r, Dir = dir, Junction = js, S0 = Math.Min(s0, s1), S1 = Math.Max(s0, s1), SideHalf = side.Half,
				Back = back < double.MaxValue ? js - dir * back : double.NaN, BackHalf = backHalf,
			});
		}

		/// <summary>
		/// Marks the ends of roads where no road is: not cut by a road they end on, not carrying on into another (<see cref="Joints"/>),
		/// on no road's paving or ribbon, not a tunnel mouth at the world's edge, and not the courses' roads (they end at their courses).
		/// A paved road is drawn rounded off there with its verge or sidewalk round the end (<see cref="RoadMesh"/>); a track's or
		/// path's ribbon narrows into the ground. They ended square, a hard edge standing over the ground.
		/// </summary>
		private static void DeadEnds()
		{
			for (int r = 0; r < Roads.Count; r++)
			{
				Road road = Roads[r];
				if (road.Kind >= RoadKind.Rally || road.Count < 3 || road == CircuitRoad || road == RallyAccess || road == ClimbAccess)
				{
					continue;
				}
				double length = road.S[road.Count - 1];
				for (int end = 0; end < 2; end++)
				{
					int k = end == 0 ? 0 : road.Count - 1;
					if (end == 0 ? road.Joined0 : road.Joined1)
					{
						continue;
					}
					bool cut = false;
					foreach (Gap g in road.Gaps)
					{
						cut |= end == 0 ? Math.Min(g.L0, g.R0) < 0.0 : Math.Max(g.L1, g.R1) > length;
					}
					if (cut || Reached(r, road.X[k], road.Z[k], Unpaved(road.Kind)))
					{
						continue;
					}
					bool portal = false;
					foreach (Portal p in Portals)
					{
						portal |= Math.Abs(p.X - road.X[k]) < p.Half + 10.0 && Math.Abs(p.Z - road.Z[k]) < p.Half + 10.0;
					}
					if (portal)
					{
						continue;
					}
					if (end == 0)
					{
						road.Dead0 = true;
					}
					else
					{
						road.Dead1 = true;
					}
				}
				// A paved dead end cut out along most of its length (a short street lying along a main road from a village's middle)
				// would only show its rounded end beside that road and its verge over it: it is cut out whole instead.
				if ((road.Dead0 || road.Dead1) && !Unpaved(road.Kind) && Covered(road, length) > length * 0.5)
				{
					road.Dead0 = road.Dead1 = false;
					road.Gaps.Clear();
					road.Gaps.Add(new Gap { C0 = -1.0, C1 = length + 1.0, L0 = -1.0, L1 = length + 1.0, R0 = -1.0, R1 = length + 1.0 });
				}
			}
		}

		/// <summary>Whether a road's cuts take out its whole length on both edges, so none of it is drawn.</summary>
		internal static bool CutWhole(Road road)
		{
			double length = road.S[road.Count - 1];
			foreach (Gap g in road.Gaps)
			{
				if (Math.Max(g.L0, g.R0) < 0.0 && Math.Min(g.L1, g.R1) > length)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>How much of a road's length its cuts take out along one edge or the other.</summary>
		private static double Covered(Road road, double length)
		{
			double cut = 0.0;
			foreach (Gap g in road.Gaps)
			{
				cut += Math.Max(0.0, Math.Min(length, Math.Max(g.L1, g.R1)) - Math.Max(0.0, Math.Min(g.L0, g.R0)));
			}
			return cut;
		}

		/// <summary>
		/// Whether a road other than r reaches (x, z): its paving or, for a track's or path's end (<paramref name="unpaved"/>), its ribbon
		/// too, with a little to spare.
		/// </summary>
		private static bool Reached(int r, double x, double z, bool unpaved)
		{
			foreach (int o in segments.RoadsNear(x, z, 48.0))
			{
				Road road = Roads[o];
				if (o == r || road.Kind >= RoadKind.Rally || (!unpaved && Unpaved(road.Kind)))
				{
					continue;
				}
				double margin = Unpaved(road.Kind) ? EdgeOf(road.Kind) + 1.0 : 2.0;
				if (segments.Nearest(o, x, z, road.Half + margin, out double d, out int _, out double _) && d < road.Half + margin)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// At a track's or path's dead end, the share of its width its ribbon (and soft edges) keep at distance <paramref name="s"/>
		/// along it: narrowing over <see cref="DeadTaper"/> to a fifth at the end, so it fades into the ground. 1 elsewhere.
		/// </summary>
		internal static double Fade(Road road, double s)
		{
			if (!Unpaved(road.Kind))
			{
				return 1.0;
			}
			double f = 1.0;
			if (road.Dead0)
			{
				f = Math.Min(f, 0.2 + 0.8 * Noise.Step(0.0, DeadTaper, s));
			}
			if (road.Dead1)
			{
				f = Math.Min(f, 0.2 + 0.8 * Noise.Step(0.0, DeadTaper, road.S[road.Count - 1] - s));
			}
			return f;
		}

		/// <summary>How far a track's or path's ribbon is kept under the surface of a paved road it runs onto (<see cref="Tuck"/>).</summary>
		private const double TuckDrop = 0.04;

		/// <summary>
		/// Keeps every track's and path's ribbon under the paved roads it meets: where a paved road's mouth was brought down to meet
		/// the road it joins (<see cref="Level"/>), a track meeting it there at the height it had before came out over it, drawn on top
		/// of the road. Such stretches are lowered to just under the drawn surface, at its centre and edges, and their neighbours eased
		/// down to them within the class's grade; their beds follow. Only ever lowered, and only where a paved surface is.
		/// </summary>
		private static void Tuck()
		{
			foreach (Road road in Roads)
			{
				if (!Unpaved(road.Kind) || road.Kind == RoadKind.Rally)
				{
					continue;
				}
				int n = road.Count;
				double top = Top(road.Kind);
				double[] cap = new double[n];
				bool any = false;
				for (int k = 0; k < n; k++)
				{
					cap[k] = double.MaxValue;
				}
				for (int i = 0; i + 1 < n; i++)
				{
					foreach (double t in new[] { 0.0, 0.5, 1.0 })
					{
						// The middle, and each side at the ribbon's edge and at its soft edge's foot (a mouth's tilted surface may be lowest
						// between them).
						for (int at = -2; at <= 2; at++)
						{
							int side = Math.Sign(at);
							double edge = Math.Abs(at) < 2 ? 0.0 : EdgeOf(road.Kind) * Fade(road, road.S[i] + (road.S[i + 1] - road.S[i]) * t);
							Point(road, i, t, side, edge, out double x, out double z, out double _);
							if (!PavedTop(x, z, out double surface))
							{
								continue;
							}
							double most = surface - TuckDrop - top;
							// The middle of a piece holds down both its ends.
							if (t < 1.0)
							{
								cap[i] = Math.Min(cap[i], most);
							}
							if (t > 0.0)
							{
								cap[i + 1] = Math.Min(cap[i + 1], most);
							}
						}
					}
				}
				for (int k = 0; k < n; k++)
				{
					if (road.Y[k] > cap[k])
					{
						road.Y[k] = cap[k];
						any = true;
					}
				}
				if (!any)
				{
					continue;
				}
				double grade = Classes[(int)road.Kind].Grade;
				for (int k = 1; k < n; k++)
				{
					road.Y[k] = Math.Min(road.Y[k], road.Y[k - 1] + grade * (road.S[k] - road.S[k - 1]));
				}
				for (int k = n - 2; k >= 0; k--)
				{
					road.Y[k] = Math.Min(road.Y[k], road.Y[k + 1] + grade * (road.S[k + 1] - road.S[k]));
				}
			}
		}

		/// <summary>The lowest drawn surface of a paved road at (x, z) (off bridge decks), from sea level, if any road's paving is there.</summary>
		private static bool PavedTop(double x, double z, out double y)
		{
			y = double.MaxValue;
			if (OnHub(x, z, out double plate))
			{
				y = plate;
			}
			int c = CellOf(z) * Cells + CellOf(x);
			for (int k = cellStart[c]; k < cellStart[c + 1]; k++)
			{
				long item = cellItems[k];
				Road road = Roads[(int)(item >> 32)];
				int i = (int)(uint)item;
				if (Unpaved(road.Kind) || road.Kind == RoadKind.Climb || Deck(road, i) || Math.Abs(road.X[i] - x) > road.Half + Flare + 12.0 || Math.Abs(road.Z[i] - z) > road.Half + Flare + 12.0)
				{
					continue;
				}
				Lines.Project(road.X, road.Z, i, x, z, out double t, out double d);
				if ((t <= 0.0 && i > 0) || (t >= 1.0 && i + 2 < road.Count))
				{
					continue;
				}
				double s = road.S[i] + (road.S[i + 1] - road.S[i]) * t;
				double half = HalfAt(road, s);
				// A dead end's rounded end reaches its half width past the end.
				if (d > half + 0.5 || !Shown(road, s))
				{
					continue;
				}
				double sx = road.X[i + 1] - road.X[i], sz = road.Z[i + 1] - road.Z[i];
				double sl = Math.Sqrt(sx * sx + sz * sz);
				double across = sl > 0.0 ? ((z - road.Z[i]) * sx - (x - road.X[i]) * sz) / sl : 0.0;
				double tilt = road.Tilt[i] + (road.Tilt[i + 1] - road.Tilt[i]) * t;
				y = Math.Min(y, road.Y[i] + (road.Y[i + 1] - road.Y[i]) * t + Top(road.Kind) + tilt * Math.Max(-half, Math.Min(half, across)));
			}
			return y < double.MaxValue;
		}

		/// <summary>Where two roads meet end to end and are drawn as one (<see cref="Joints"/>): the two roads and the point.</summary>
		private struct Joint
		{
			public int A;
			public int B;
			public double X;
			public double Z;
		}

		private static readonly List<Joint> joints = new List<Joint>();

		/// <summary>
		/// Where a road's end is another road's end (a lane on from a farm to the next, a street on from a main road's end), the two
		/// carry straight on as one road: both take the side across the bend between them at the joint, so their ribbons meet edge to
		/// edge; their surfaces are eased to one height there; a narrower one widens to the other's width over
		/// <see cref="TaperLength"/>; and neither is cut for the other near the joint (<see cref="Joined"/>). They were cut like a
		/// junction: the later one's end was cut along the earlier one's square end and flared, a notch with ground showing each side;
		/// where a main road ended in a village with its streets starting there, its square end stood out across them. Where more
		/// roads end at one place, the biggest carries on into the straightest of the rest, and the others meet the two at a junction
		/// (they must be drawn under both). Two tracks or paths join the same way (their ribbons overlapped). A bend sharper than
		/// <see cref="JointTurn"/>, a road that hooks round near its end, or a road passing through the place leaves it a junction. The
		/// roads' lines are not moved.
		/// </summary>
		private static void Joints()
		{
			joints.Clear();
			Hubs.Clear();
			Meet();
			Overlaps();
			// Road ends by unit cell.
			Dictionary<long, List<(int r, int end)>> ends = new Dictionary<long, List<(int, int)>>();
			for (int r = 0; r < Roads.Count; r++)
			{
				Road road = Roads[r];
				if (road.Kind >= RoadKind.Rally || road.Count < 3)
				{
					continue;
				}
				for (int end = 0; end < 2; end++)
				{
					int k = end == 0 ? 0 : road.Count - 1;
					long key = ((long)Math.Floor(road.X[k]) << 32) | (uint)(int)Math.Floor(road.Z[k]);
					if (!ends.TryGetValue(key, out List<(int, int)> list))
					{
						list = new List<(int, int)>();
						ends[key] = list;
					}
					list.Add((r, end));
				}
			}
			List<(int r, int end)> here = new List<(int, int)>();
			for (int r = 0; r < Roads.Count; r++)
			{
				Road a = Roads[r];
				if (a.Kind >= RoadKind.Rally || a.Count < 3)
				{
					continue;
				}
				for (int ea = 0; ea < 2; ea++)
				{
					int ka = ea == 0 ? 0 : a.Count - 1;
					double x = a.X[ka], z = a.Z[ka];
					// Every end of a road, paved or not as this one is, within half a unit; each such place is taken once, from the
					// first of its ends.
					here.Clear();
					int cx = (int)Math.Floor(x), cz = (int)Math.Floor(z);
					for (int dz = -1; dz <= 1; dz++)
					{
						for (int dx = -1; dx <= 1; dx++)
						{
							if (!ends.TryGetValue(((long)(cx + dx) << 32) | (uint)(cz + dz), out List<(int r, int end)> list))
							{
								continue;
							}
							foreach ((int o, int eo) in list)
							{
								Road b = Roads[o];
								int kb = eo == 0 ? 0 : b.Count - 1;
								if (Unpaved(b.Kind) == Unpaved(a.Kind) && Math.Abs(b.X[kb] - x) < 0.5 && Math.Abs(b.Z[kb] - z) < 0.5)
								{
									here.Add((o, eo));
								}
							}
						}
					}
					here.Sort((p, q) => p.r != q.r ? p.r.CompareTo(q.r) : p.end.CompareTo(q.end));
					if (here.Count < 2 || here[0].r != r || here[0].end != ea)
					{
						continue;
					}
					// Three or more paved roads, counting one through the place twice: one plate for them all, if they make one.
					if (!Unpaved(a.Kind) && TryHub(here, x, z))
					{
						continue;
					}
					if (Covered(here, x, z, Unpaved(a.Kind)))
					{
						continue;
					}
					// The pair that carries on: with the biggest road there (then the first built), the straightest of the rest; any
					// other road ending there must be drawn under both (it meets them as at any junction).
					here.Sort((p, q) => Roads[p.r].Kind != Roads[q.r].Kind ? Roads[p.r].Kind.CompareTo(Roads[q.r].Kind) : p.r.CompareTo(q.r));
					int bi = -1, bj = -1;
					double best = here.Count == 2 ? CornerTurn : JointTurn;
					for (int i = 0; i < here.Count && bi < 0; i++)
					{
						for (int j = i + 1; j < here.Count; j++)
						{
							double cos = Carries(here[i], here[j]);
							if (cos >= best && Under(here, i, j))
							{
								best = cos;
								bi = i;
								bj = j;
							}
						}
					}
					if (bi < 0)
					{
						continue;
					}
					Join(here[bi], here[bj], x, z);
				}
			}
		}

		/// <summary>Road ends nearer each other than this (and not one point) are brought to one point (<see cref="Meet"/>).</summary>
		private const double MeetMost = 8.0;

		/// <summary>How far along a road its end's move to meet another's is eased in (<see cref="Meet"/>).</summary>
		private const double MeetEase = 40.0;

		/// <summary>
		/// Road ends a few units apart brought to one point: the smaller road's end (then the later built's) moves to the other's. Two
		/// routes found to one place by different ways, or a road snapped to the nearest point of another that was later split there,
		/// ended 1 to 6 apart; the place was then neither a joint nor a hub (their ends must be one point) but a junction of ends, and the
		/// mouths cut for each other left wedges of ground between (Farm 82, node 480, seven places). Not a course's road, a bridge's end
		/// or a tunnel's.
		/// </summary>
		private static void Meet()
		{
			for (int r = 0; r < Roads.Count; r++)
			{
				for (int end = 0; end < 2; end++)
				{
					Road a = Roads[r];
					if (a.Kind >= RoadKind.Rally || a.Count < 3)
					{
						continue;
					}
					int ka = end == 0 ? 0 : a.Count - 1;
					if (a.Bridge[ka] || Portals.Exists(p => p.Road == r))
					{
						continue;
					}
					// The road it moves to: the biggest (then the first built) with an end that near, bigger or earlier than this one.
					int to = -1, tk = -1;
					foreach (int o in segments.RoadsNear(a.X[ka], a.Z[ka], MeetMost + 1.0))
					{
						Road b = Roads[o];
						if (o == r || b.Kind >= RoadKind.Rally || b.Count < 3 || Unpaved(b.Kind) != Unpaved(a.Kind) || b.Kind > a.Kind || (b.Kind == a.Kind && o > r))
						{
							continue;
						}
						foreach (int kb in new[] { 0, b.Count - 1 })
						{
							double dx = b.X[kb] - a.X[ka], dz = b.Z[kb] - a.Z[ka], d2 = dx * dx + dz * dz;
							if (d2 > 1e-6 && d2 < MeetMost * MeetMost && (to < 0 || b.Kind < Roads[to].Kind || (b.Kind == Roads[to].Kind && o < to)))
							{
								to = o;
								tk = kb;
							}
						}
					}
					if (to < 0)
					{
						continue;
					}
					// The move eased in over the last MeetEase, so the road doesn't kink at its end (a kink stops it joining: Hooked).
					double mx = Roads[to].X[tk] - a.X[ka], mz = Roads[to].Z[tk] - a.Z[ka], length = a.S[a.Count - 1];
					for (int i = 0; i < a.Count; i++)
					{
						double from = end == 0 ? a.S[i] : length - a.S[i];
						if (from < MeetEase && !a.Bridge[i])
						{
							double w = 1.0 - from / MeetEase;
							a.X[i] += mx * w;
							a.Z[i] += mz * w;
						}
					}
					a.X[ka] = Roads[to].X[tk];
					a.Z[ka] = Roads[to].Z[tk];
					Lengths(a);
					segments.Replace(r, a, a);
				}
			}
		}

		/// <summary>The most two road ends can be apart, one road running on past the other's end along it, for <see cref="Overlaps"/> to bring them to one point.</summary>
		private const double OverlapMost = 48.0;

		/// <summary>
		/// Two roads that meet end to end but overlap there (one's end lies on the other's centre line, the other running on past it back
		/// along the first, its end 10 to 48 further: two routes found to one point by different ways) are brought to one point: the one
		/// that runs on past is cut back to the other's end, so <see cref="Joints"/> draws them as one road round the bend. Left as they
		/// were, the one running on was cut under the other and its square end, or a wedge of ground, showed in the bend. Only where no
		/// third road ends near; the smaller road (then the later built) is the one cut back; never a bridge's samples or a course's road.
		/// </summary>
		private static void Overlaps()
		{
			for (int r = 0; r < Roads.Count; r++)
			{
				for (int end = 0; end < 2; end++)
				{
					Road a = Roads[r];
					if (!Overlappable(a))
					{
						continue;
					}
					int ka = end == 0 ? 0 : a.Count - 1;
					double x = a.X[ka], z = a.Z[ka];
					// The other road ends near: exactly one, of a's kind of surface.
					int other = -1, oend = -1, near = 0;
					foreach (int o in segments.RoadsNear(x, z, OverlapMost))
					{
						Road b = Roads[o];
						if (o == r || b.Kind >= RoadKind.Rally || b.Count < 3 || Unpaved(b.Kind) != Unpaved(a.Kind))
						{
							continue;
						}
						for (int eb = 0; eb < 2; eb++)
						{
							int kb = eb == 0 ? 0 : b.Count - 1;
							double dx = b.X[kb] - x, dz = b.Z[kb] - z;
							if (dx * dx + dz * dz <= OverlapMost * OverlapMost)
							{
								near++;
								other = o;
								oend = eb;
							}
						}
					}
					if (near != 1)
					{
						continue;
					}
					// Which runs on past the other's end: cut the smaller back if both do.
					bool aOnB = Overlap(r, end, other, oend, out int k1, out double t1);
					bool bOnA = Overlap(other, oend, r, end, out int k2, out double t2);
					Road ob = Roads[other];
					bool aSmaller = a.Kind > ob.Kind || (a.Kind == ob.Kind && r > other);
					if (bOnA && (!aOnB || aSmaller))
					{
						CutBack(r, end, k2, t2, Roads[other], oend);
					}
					else if (aOnB)
					{
						CutBack(other, oend, k1, t1, a, end);
					}
				}
			}
		}

		/// <summary>Whether a road may be cut back at an end by <see cref="Overlaps"/>: not a course's own road or its access.</summary>
		private static bool Overlappable(Road road)
		{
			return road.Kind < RoadKind.Rally && road.Count >= 3 && road != CircuitRoad && road != RallyAccess && road != ClimbAccess;
		}

		/// <summary>
		/// Whether road <paramref name="r"/>'s end <paramref name="end"/> lies on road <paramref name="o"/>'s centre line within
		/// <see cref="OverlapMost"/> of <paramref name="o"/>'s end <paramref name="oend"/>, that road running on from there back along r
		/// (not crossing it), with no bridge in the way: where on o (piece, fraction) it lies.
		/// </summary>
		private static bool Overlap(int r, int end, int o, int oend, out int piece, out double along)
		{
			piece = -1;
			along = 0.0;
			Road a = Roads[r], b = Roads[o];
			if (!Overlappable(b))
			{
				return false;
			}
			int ka = end == 0 ? 0 : a.Count - 1;
			double x = a.X[ka], z = a.Z[ka], best = Math.Min(a.Half, b.Half) * 0.5;
			int n = b.Count, kb = oend == 0 ? 0 : n - 1;
			for (int j = 0; j + 1 < n; j++)
			{
				int i = oend == 0 ? j : n - 2 - j;
				double from = oend == 0 ? b.S[i] : b.S[n - 1] - b.S[i + 1];
				if (from > OverlapMost)
				{
					break;
				}
				if (b.Bridge[i] || b.Bridge[i + 1])
				{
					return false;
				}
				Lines.Project(b.X, b.Z, i, x, z, out double t, out double d);
				if (d < best)
				{
					best = d;
					piece = i;
					along = t;
				}
			}
			if (piece < 0)
			{
				return false;
			}
			double s = b.S[piece] + (b.S[piece + 1] - b.S[piece]) * along;
			double past = oend == 0 ? s : b.S[n - 1] - s;
			if (past < 10.0 || b.S[n - 1] - past < 3.0 * OverlapMost)
			{
				return false;
			}
			// o runs on towards its end the way r came from: against r's way out of its end.
			Direction(a, end, out double ax, out double az);
			double bx = b.X[kb] - x, bz = b.Z[kb] - z, bl = Math.Sqrt(bx * bx + bz * bz);
			return bl > 1e-6 && (ax * bx + az * bz) / bl < -0.7;
		}

		/// <summary>
		/// Road <paramref name="o"/> cut back at its end <paramref name="oend"/> to the point at <paramref name="along"/> on piece
		/// <paramref name="piece"/>, which is then put exactly on road <paramref name="a"/>'s end <paramref name="end"/>.
		/// </summary>
		private static void CutBack(int o, int oend, int piece, double along, Road a, int end)
		{
			Road b = Roads[o];
			int ka = end == 0 ? 0 : a.Count - 1;
			// The samples kept, and the new end in place of the piece's far one (a sample within a unit of it is moved there instead).
			int keep0, keep1;
			double len = b.S[piece + 1] - b.S[piece];
			if (oend == 1)
			{
				keep0 = 0;
				keep1 = along * len < 1.0 ? piece : piece + 1;
			}
			else
			{
				keep0 = (1.0 - along) * len < 1.0 ? piece + 1 : piece;
				keep1 = b.Count - 1;
			}
			double y = b.Y[piece] + (b.Y[piece + 1] - b.Y[piece]) * along;
			Road cut = Part(b, keep0, keep1);
			int k = oend == 0 ? 0 : cut.Count - 1;
			cut.X[k] = a.X[ka];
			cut.Z[k] = a.Z[ka];
			cut.Y[k] = y;
			cut.Bridge[k] = false;
			Lengths(cut);
			Roads[o] = cut;
			segments.Replace(o, b, cut);
		}

		/// <summary>
		/// How straight road end <paramref name="p"/> carries on into end <paramref name="q"/> at their joint: the cosine of the bend
		/// between them, or -1 if they cannot be drawn as one road (one hooks round, or their widths differ by more than a shoulder).
		/// </summary>
		private static double Carries((int r, int end) p, (int r, int end) q)
		{
			Road a = Roads[p.r], b = Roads[q.r];
			if (Math.Abs(a.Half - b.Half) > Shoulder || Hooked(a, p.end) || Hooked(b, q.end))
			{
				return -1.0;
			}
			Direction(a, p.end, out double ix, out double iz);
			Direction(b, q.end, out double ox, out double oz);
			// Into the joint along a, out of it along b.
			return -(ix * ox + iz * oz);
		}

		/// <summary>The unit direction out of the road at its start (0) or end (1), along its end piece.</summary>
		private static void Direction(Road road, int end, out double dx, out double dz)
		{
			int k = end == 0 ? 0 : road.Count - 1, nk = end == 0 ? 1 : road.Count - 2;
			dx = road.X[k] - road.X[nk];
			dz = road.Z[k] - road.Z[nk];
			double l = Math.Sqrt(dx * dx + dz * dz);
			dx /= Math.Max(1e-9, l);
			dz /= Math.Max(1e-9, l);
		}

		/// <summary>Whether every road end in <paramref name="here"/> but i and j is of a road drawn under both of theirs (smaller, or of their class and built after).</summary>
		private static bool Under(List<(int r, int end)> here, int i, int j)
		{
			for (int k = 0; k < here.Count; k++)
			{
				if (k == i || k == j)
				{
					continue;
				}
				foreach (int m in new[] { here[i].r, here[j].r })
				{
					if (Roads[here[k].r].Kind < Roads[m].Kind || (Roads[here[k].r].Kind == Roads[m].Kind && here[k].r < m))
					{
						return false;
					}
				}
			}
			return true;
		}

		/// <summary>Joins road end p to road end q at (x, z) (see <see cref="Joints"/>).</summary>
		private static void Join((int r, int end) p, (int r, int end) q, double x, double z)
		{
			Road a = Roads[p.r], b = Roads[q.r];
			int ea = p.end, eb = q.end;
			int ka = ea == 0 ? 0 : a.Count - 1, kb = eb == 0 ? 0 : b.Count - 1;
			// Ends taken as one within half a unit are made one point, so the two ribbons' end edges meet (two footpaths ending 0.2 apart
			// on a street in a town's terraces were drawn with a step between them).
			double mx = (a.X[ka] + b.X[kb]) * 0.5, mz = (a.Z[ka] + b.Z[kb]) * 0.5;
			a.X[ka] = b.X[kb] = mx;
			a.Z[ka] = b.Z[kb] = mz;
			Lengths(a);
			Lengths(b);
			Direction(a, ea, out double ix, out double iz);
			Direction(b, eb, out double ox, out double oz);
			// The way through the joint, from a into b, halfway round the bend.
			double tx = ix - ox, tz = iz - oz, tl = Math.Sqrt(tx * tx + tz * tz);
			tx /= tl;
			tz /= tl;
			// Each road's own forward way at the joint, and the side to its left.
			SetJoint(a, ea, ea == 1 ? tx : -tx, ea == 1 ? tz : -tz, b.Half);
			SetJoint(b, eb, eb == 0 ? tx : -tx, eb == 0 ? tz : -tz, a.Half);
			// One surface height at the joint, eased into each road.
			double surface = (a.Y[ka] + Top(a.Kind) + b.Y[kb] + Top(b.Kind)) * 0.5;
			Ease(a, ea, surface - Top(a.Kind) - a.Y[ka]);
			Ease(b, eb, surface - Top(b.Kind) - b.Y[kb]);
			joints.Add(new Joint { A = p.r, B = q.r, X = x, Z = z });
		}

		/// <summary>Whether the road's pieces within reach of its start (0) or end (1) turn more than 45 degrees from the one at that end.</summary>
		private static bool Hooked(Road road, int end)
		{
			int n = road.Count;
			int k0 = end == 0 ? 0 : n - 2;
			double lx = road.X[k0 + 1] - road.X[k0], lz = road.Z[k0 + 1] - road.Z[k0];
			double ll = Math.Sqrt(lx * lx + lz * lz);
			int pieces = (int)Math.Ceiling((road.Half + Flare + FlareLength) / Step);
			for (int j = 1; j <= pieces; j++)
			{
				int k = end == 0 ? k0 + j : k0 - j;
				if (k < 0 || k + 1 >= n)
				{
					break;
				}
				double px = road.X[k + 1] - road.X[k], pz = road.Z[k + 1] - road.Z[k];
				double pl = Math.Sqrt(px * px + pz * pz);
				if (ll > 1e-6 && pl > 1e-6 && (px * lx + pz * lz) / (pl * ll) < 0.7071)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Whether a road other than those ending in <paramref name="here"/> has its paving (or, for <paramref name="unpaved"/> ends,
		/// its paving or ribbon) at (x, z): one passing through, so the ends there meet it at a junction.
		/// </summary>
		private static bool Covered(List<(int r, int end)> here, double x, double z, bool unpaved)
		{
			foreach (int o in segments.RoadsNear(x, z, 40.0))
			{
				Road road = Roads[o];
				// A paved road through counts for ribbons' ends too: two ribbons ending on a lane's paving each go under it (Tuck), and
				// joined they were eased to one height over it.
				if (here.Exists(h => h.r == o) || (!unpaved && Unpaved(road.Kind)) || road.Kind >= RoadKind.Rally)
				{
					continue;
				}
				double margin = Unpaved(road.Kind) ? EdgeOf(road.Kind) : 1.0;
				if (segments.Nearest(o, x, z, road.Half + margin, out double d, out int _, out double _) && d < road.Half + margin)
				{
					return true;
				}
			}
			return false;
		}

		private static void SetJoint(Road road, int end, double fx, double fz, double otherHalf)
		{
			double taper = otherHalf > road.Half + 1e-9 ? otherHalf : 0.0;
			if (end == 0)
			{
				road.Joined0 = true;
				road.Side0X = -fz;
				road.Side0Z = fx;
				road.Taper0 = taper;
			}
			else
			{
				road.Joined1 = true;
				road.Side1X = -fz;
				road.Side1Z = fx;
				road.Taper1 = taper;
			}
		}

		/// <summary>Raises (or lowers) the road by <paramref name="by"/> at its start (0) or end (1), fading over <see cref="JointEase"/>; bridge decks over water stay.</summary>
		private static void Ease(Road road, int end, double by)
		{
			int n = road.Count;
			double length = road.S[n - 1];
			for (int k = 0; k < n; k++)
			{
				double from = end == 0 ? road.S[k] : length - road.S[k];
				if (from >= JointEase)
				{
					continue;
				}
				if (!road.Over[k])
				{
					road.Y[k] += by * (1.0 - Noise.Step(0.0, JointEase, from));
				}
			}
		}

		/// <summary>
		/// Whether roads a and b meet end to end near (x, z) (<see cref="Joints"/>), so neither is cut for the other there. Near: as far
		/// as either's paving can reach the other's round their bend. Shared with tools/meshcheck.
		/// </summary>
		internal static bool Joined(int a, int b, double x, double z)
		{
			if (a < 0 || b < 0)
			{
				return false;
			}
			if (Hubs.Count > 0 && HubMates(a, b, x, z))
			{
				return true;
			}
			if (!(Roads[a].Joined0 || Roads[a].Joined1) || !(Roads[b].Joined0 || Roads[b].Joined1))
			{
				return false;
			}
			foreach (Joint j in joints)
			{
				if ((j.A == a && j.B == b) || (j.A == b && j.B == a))
				{
					double reach = Roads[a].Half + Roads[b].Half + Flare + FlareLength;
					double dx = x - j.X, dz = z - j.Z;
					if (dx * dx + dz * dz < reach * reach)
					{
						return true;
					}
				}
			}
			return false;
		}

		// ---- hubs: three or more roads ending at one place ---------------------------------------------------------

		/// <summary>
		/// Where three or more roads end at one place (a village's middle, where every main road through it starts or ends), one paved
		/// plate (<see cref="Joints"/>): each road (an arm) is cut square where it is clear of the arms either side of it, and the plate
		/// fills the place between the cuts, its outline running along the arms' edges and round each corner between two arms in a
		/// curve, with a verge or sidewalk all round. The arms were drawn as one pair carrying on and the rest cut against them: square
		/// ends stood out across the others, and a wedge of ground showed between them in the middle of every such village.
		/// </summary>
		internal sealed class Hub
		{
			public double X;
			public double Z;
			/// <summary>
			/// Per arm, in order round the place (anticlockwise, x right and z up): the road, the distance along it at the place, the way
			/// out along it (1 on along the road, -1 back), and how far out it is cut. A road through the place is two arms.
			/// </summary>
			public int[] Arm;
			public double[] At;
			public int[] Dir;
			public double[] Cut;
			/// <summary>
			/// The plate's outline, anticlockwise: points, their surface heights (from sea level), and for a point on an arm's edge the arm
			/// (-1 for a point of a corner's curve), its distance out from the place (negative: back past it) and its
			/// side (1 the arm's left looking out from the place).
			/// </summary>
			public double[] PX, PZ, PY;
			public int[] VArm;
			public double[] VU;
			public int[] VSide;
			/// <summary>Per outline edge (point k to k + 1): the corner it lies in (the arm whose left side starts it), or -1 across an arm's cut.</summary>
			public int[] Corner;
			/// <summary>The plate's triangles, three outline points each.</summary>
			public int[] Tris;
			public double MinX, MaxX, MinZ, MaxZ;
			/// <summary>How far from the place the arms' cuts and the plate reach, with their mouths (see <see cref="Joined"/>).</summary>
			public double Reach;
			/// <summary>The biggest arm's class: the plate is surfaced as it is.</summary>
			public RoadKind Kind;
		}

		internal static readonly List<Hub> Hubs = new List<Hub>();

		/// <summary>The corner's curve between two arms starts this far out along each arm's edge from where the edges meet.</summary>
		private const double HubCorner = 12.0;

		/// <summary>The arms' edges are looked along this far out from the place for where they meet, and this far back past it.</summary>
		private const double HubAhead = 100.0, HubBehind = 60.0;

		/// <summary>A road whose paving is on the place and whose end is this near it along the road ends there (an arm from its end).</summary>
		private const double HubNear = 24.0;

		/// <summary>How far in from its end a road is looked along for a hook (<see cref="Unhook"/>).</summary>
		private const double HubHook = 32.0;

		/// <summary>No arm is cut further than this from the place (a plate that big is no junction: the roads stay as they were).</summary>
		private const double HubMost = 80.0;

		/// <summary>
		/// Makes a hub of the road ends in <paramref name="here"/> at (x, z) (all within half a unit of it) and any road whose paving
		/// is on the place: one ending near it is an arm from its end, one passing through two arms. At least three roads must end
		/// there, or two with one passing through, and at most one pass through. False: nothing is changed.
		/// </summary>
		private static bool TryHub(List<(int r, int end)> here, double x, double z)
		{
			List<(int r, double at, int dir)> found = new List<(int, double, int)>();
			foreach ((int r, int end) in here)
			{
				Road road = Roads[r];
				found.Add((r, Unhook(road, end), end == 0 ? 1 : -1));
			}
			// Roads through the place (their paving on it, the place well inside their length): an arm each way.
			int through = 0, ends = here.Count;
			foreach (int o in segments.RoadsNear(x, z, 40.0))
			{
				Road road = Roads[o];
				if (here.Exists(h => h.r == o) || Unpaved(road.Kind) || road.Kind >= RoadKind.Rally || road.Count < 3)
				{
					continue;
				}
				if (!segments.Nearest(o, x, z, road.Half + 1.0, out double d, out int k, out double t) || d >= road.Half + 1.0)
				{
					continue;
				}
				double at = road.S[k] + (road.S[k + 1] - road.S[k]) * t, length = road.S[road.Count - 1];
				// A road ending just short of the place or just past it (its end on another's paving there) is an arm from its end.
				if (at <= HubNear || at >= length - HubNear)
				{
					found.Add((o, Unhook(road, at <= HubNear ? 0 : 1), at <= HubNear ? 1 : -1));
					ends++;
					continue;
				}
				// Whether each arm has room for its cut is MakeHub's to say (a farm lane's yard 50 past the place had room enough).
				found.Add((o, at, 1));
				found.Add((o, at, -1));
				through++;
			}
			// Three ends, or two and a road through (a crossroads of two roads ending at one point on a third: cut for it one by one,
			// a sliver of ground was left between their mouths, Farm 88).
			if (ends + 2 * through < 4 && ends < 3 || through > 1)
			{
				return false;
			}
			// Ends a few units from a place already made a hub are in it (taken there as roads ending near it).
			foreach ((int r, double _, int _) in found)
			{
				if (HubMates(r, r, x, z))
				{
					return false;
				}
			}
			// An arm running on alongside the next one round (a street leaving the place at a few degrees to a main road) is left out,
			// to meet the plate's arms as at any junction, and the hub made of the rest.
			while (found.Count >= 3)
			{
				if (MakeHub(found, x, z, through > 0, out (int r, double at, int dir) drop))
				{
					return true;
				}
				if (drop.r < 0)
				{
					return false;
				}
				found.Remove(drop);
			}
			return false;
		}

		/// <summary>
		/// Makes a hub of the arms <paramref name="found"/> at (x, z) (<paramref name="through"/>: one road passes through, and keeps its
		/// height), if every arm is clear of the next within <see cref="HubMost"/> and the plate's outline is a simple loop; the roads
		/// ending there are eased to one surface at the place. False: nothing is changed, and <paramref name="drop"/> is the arm that
		/// ran on alongside the next one (its road -1 if none did).
		/// </summary>
		private static bool MakeHub(List<(int r, double at, int dir)> found, double x, double z, bool through, out (int r, double at, int dir) drop)
		{
			drop = (-1, 0.0, 0);
			int n = found.Count;
			// Round the place by the way each arm leaves it.
			List<(int r, double at, int dir, double angle)> arms = new List<(int, double, int, double)>();
			foreach ((int r, double at, int dir) in found)
			{
				ArmEdge(Roads[r], at, dir, 0.0, 0, out double ax, out double az, out double _);
				ArmEdge(Roads[r], at, dir, 6.0, 0, out double bx, out double bz, out double _);
				arms.Add((r, at, dir, Atan2(bz - az, bx - ax)));
			}
			arms.Sort((p, q) => p.angle != q.angle ? p.angle.CompareTo(q.angle) : p.r != q.r ? p.r.CompareTo(q.r) : p.dir.CompareTo(q.dir));
			// Each corner (arm i's left edge and arm i + 1's right edge): where the curve starts on each, the point the edges meet at
			// (the curve's control point), or none (edges about parallel, a straight side).
			double[] fromLeft = new double[n], fromRight = new double[n], cx = new double[n], cz = new double[n];
			bool[] curved = new bool[n];
			// Which arm of a corner gives way if the two run on alongside each other: the smaller road (then the later built), never
			// one through the place; -1 if both pass through.
			int Yields(int i, int j)
			{
				Road ri = Roads[arms[i].r], rj = Roads[arms[j].r];
				bool under = ri.Kind > rj.Kind || (ri.Kind == rj.Kind && arms[i].r > arms[j].r);
				bool iThrough = Twice(arms, arms[i].r), jThrough = Twice(arms, arms[j].r);
				int k = (under && !iThrough) || jThrough ? i : j;
				return Twice(arms, arms[k].r) ? -1 : k;
			}
			for (int i = 0; i < n; i++)
			{
				int j = (i + 1) % n;
				Road a = Roads[arms[i].r], b = Roads[arms[j].r];
				if (!EdgesMeet(a, arms[i].at, arms[i].dir, b, arms[j].at, arms[j].dir, out double ua, out double ub, out cx[i], out cz[i]))
				{
					// No meeting: only a side about straight across (arms about opposite) may do without one.
					double turn = arms[j].angle - arms[i].angle + (j == 0 ? 2.0 * DetMath.Pi : 0.0);
					if (turn < 0.5 * DetMath.Pi || turn > 1.5 * DetMath.Pi)
					{
						// The one drawn under the other, unless it is a road through the place.
						int k = Yields(i, j);
						if (k < 0)
						{
							return false;
						}
						drop = (arms[k].r, arms[k].at, arms[k].dir);
						return false;
					}
					fromLeft[i] = 0.0;
					fromRight[j] = 0.0;
					continue;
				}
				curved[i] = true;
				fromLeft[i] = ua + HubCorner;
				fromRight[j] = ub + HubCorner;
			}
			double[] cut = new double[n];
			for (int i = 0; i < n; i++)
			{
				Road road = Roads[arms[i].r];
				cut[i] = Math.Max(1.0, Math.Max(fromLeft[i], fromRight[i]));
				double room = arms[i].dir > 0 ? road.S[road.Count - 1] - arms[i].at : arms[i].at;
				if (cut[i] > HubMost || cut[i] > room - 2.0 * Step)
				{
					// Edges meeting that far out are an arm leaving at a few degrees to its neighbour (a short street beside a main road):
					// the corner's smaller road is left out, as above, so the rest can still be one plate.
					int j = fromLeft[i] >= fromRight[i] ? (i + 1) % n : (i + n - 1) % n;
					int k = Yields(i, j);
					if (k >= 0)
					{
						drop = (arms[k].r, arms[k].at, arms[k].dir);
					}
					return false;
				}
			}
			// The outline: each arm's cut (right to left), down its left edge to the corner's curve, round the curve, up the next arm's
			// right edge to its cut.
			List<(double x, double z, int arm, double u, int side, int corner)> outline = new List<(double, double, int, double, int, int)>();
			void OnArm(int i, double u, int side, int corner)
			{
				ArmEdge(Roads[arms[i].r], arms[i].at, arms[i].dir, u, side, out double px, out double pz, out double _);
				outline.Add((px, pz, i, u, side, corner));
			}
			for (int i = 0; i < n; i++)
			{
				int j = (i + 1) % n;
				OnArm(i, cut[i], -1, -1);
				OnArm(i, cut[i], 1, i);
				for (double u = cut[i]; u > fromLeft[i] + 1e-6;)
				{
					u = Math.Max(fromLeft[i], u - 2.0);
					OnArm(i, u, 1, i);
				}
				if (curved[i])
				{
					ArmEdge(Roads[arms[i].r], arms[i].at, arms[i].dir, fromLeft[i], 1, out double ax, out double az, out double _);
					ArmEdge(Roads[arms[j].r], arms[j].at, arms[j].dir, fromRight[j], -1, out double bx, out double bz, out double _);
					const int steps = 10;
					for (int k = 1; k < steps; k++)
					{
						double t = k / (double)steps;
						double px = (1.0 - t) * (1.0 - t) * ax + 2.0 * (1.0 - t) * t * cx[i] + t * t * bx;
						double pz = (1.0 - t) * (1.0 - t) * az + 2.0 * (1.0 - t) * t * cz[i] + t * t * bz;
						outline.Add((px, pz, -1, double.NaN, 0, i));
					}
				}
				for (double u = fromRight[j]; u < cut[j] - 1e-6; u += 2.0)
				{
					OnArm(j, u, -1, i);
				}
			}
			// Points closer than a twentieth of a unit are one.
			for (int k = outline.Count - 1; k >= 0 && outline.Count > 3; k--)
			{
				var p = outline[k];
				var q = outline[(k + 1) % outline.Count];
				if (Math.Abs(p.x - q.x) < 0.05 && Math.Abs(p.z - q.z) < 0.05)
				{
					outline.RemoveAt(p.arm >= 0 && q.arm < 0 ? (k + 1) % outline.Count : k);
				}
			}
			int m = outline.Count;
			double[] xs = new double[m], zs = new double[m];
			for (int k = 0; k < m; k++)
			{
				xs[k] = outline[k].x;
				zs[k] = outline[k].z;
			}
			if (!Simple(xs, zs) || Crossed(arms, xs, zs, x, z))
			{
				return false;
			}
			Hub hub = new Hub
			{
				X = x,
				Z = z,
				Arm = new int[n],
				At = new double[n],
				Dir = new int[n],
				Cut = cut,
				PX = xs,
				PZ = zs,
				PY = new double[m],
				VArm = new int[m],
				VU = new double[m],
				VSide = new int[m],
				Corner = new int[m],
				Kind = RoadKind.Lane,
			};
			double reach = 0.0, surface = 0.0, ends = 0.0;
			for (int i = 0; i < n; i++)
			{
				Road road = Roads[arms[i].r];
				hub.Arm[i] = arms[i].r;
				hub.At[i] = arms[i].at;
				hub.Dir[i] = arms[i].dir;
				hub.Kind = road.Kind < hub.Kind ? road.Kind : hub.Kind;
				reach = Math.Max(reach, cut[i] + road.Half + Flare + FlareLength);
				Locate(road, arms[i].at, out int k, out double t);
				double top = road.Y[k] + (road.Y[k + 1] - road.Y[k]) * t + Top(road.Kind);
				// A road through the place keeps its height; the roads ending there are eased to it (else to the mean of theirs).
				if (!through || Twice(arms, arms[i].r))
				{
					surface = through ? top : surface + top;
					ends = through ? 1.0 : ends + 1.0;
				}
			}
			hub.Reach = reach;
			for (int k = 0; k < m; k++)
			{
				hub.VArm[k] = outline[k].arm;
				hub.VU[k] = outline[k].u;
				hub.VSide[k] = outline[k].side;
				hub.Corner[k] = outline[k].corner;
			}
			// One surface height at the place, eased into each arm that ends there.
			surface /= ends;
			for (int i = 0; i < n; i++)
			{
				Road road = Roads[arms[i].r];
				if (!Twice(arms, arms[i].r))
				{
					int k = arms[i].dir > 0 ? 0 : road.Count - 1;
					Ease(road, arms[i].dir > 0 ? 0 : 1, surface - Top(road.Kind) - road.Y[k]);
				}
			}
			Hubs.Add(hub);
			return true;
		}

		/// <summary>Whether road r is two of the arms (it passes through the place).</summary>
		private static bool Twice(List<(int r, double at, int dir, double angle)> arms, int r)
		{
			int count = 0;
			foreach (var arm in arms)
			{
				count += arm.r == r ? 1 : 0;
			}
			return count > 1;
		}

		/// <summary>
		/// Where an arm from the road's start (0) or end (1) begins: the end itself, or, where the road hooks round in its last
		/// <see cref="HubHook"/> (it ran past the place and turned back onto it), the first sample in from the end after which it keeps
		/// within 20 degrees of its way there. The plate covers the hook.
		/// </summary>
		private static double Unhook(Road road, int end)
		{
			int n = road.Count;
			double length = road.S[n - 1];
			if (length < 2.0 * HubHook)
			{
				return end == 0 ? 0.0 : length;
			}
			// The way in at the hook's reach, and the innermost piece within it that turns from it.
			Locate(road, end == 0 ? HubHook : length - HubHook, out int lead, out double _);
			double lx = road.X[lead + 1] - road.X[lead], lz = road.Z[lead + 1] - road.Z[lead];
			double ll = Math.Sqrt(lx * lx + lz * lz);
			double at = end == 0 ? 0.0 : length;
			for (int i = 0; i + 1 < n; i++)
			{
				double from = end == 0 ? road.S[i + 1] : length - road.S[i];
				if (from > HubHook)
				{
					continue;
				}
				double px = road.X[i + 1] - road.X[i], pz = road.Z[i + 1] - road.Z[i];
				double pl = Math.Sqrt(px * px + pz * pz);
				if (pl > 1e-6 && ll > 1e-6 && (px * lx + pz * lz) / (pl * ll) < 0.9397)
				{
					at = end == 0 ? Math.Max(at, road.S[i + 1]) : Math.Min(at, road.S[i]);
				}
			}
			return at;
		}

		/// <summary>
		/// A point of an arm's edge: <paramref name="u"/> out from distance <paramref name="at"/> along the road, on along it
		/// (<paramref name="dir"/> 1) or back (-1), on <paramref name="side"/> (1 the left looking out, 0 the centre); back past
		/// <paramref name="at"/> (u negative), carried on straight from there, square to the road.
		/// </summary>
		private static void ArmEdge(Road road, double at, int dir, double u, int side, out double x, out double z, out double y, double beyond = 0.0)
		{
			double length = road.S[road.Count - 1];
			if (u >= 0.0)
			{
				Locate(road, Math.Max(0.0, Math.Min(length, at + dir * u)), out int i, out double t);
				Point(road, i, t, dir * side, side == 0 ? 0.0 : beyond, out x, out z, out y);
				return;
			}
			Locate(road, at, out int k, out double f);
			double ox = (road.X[k + 1] - road.X[k]) * dir, oz = (road.Z[k + 1] - road.Z[k]) * dir;
			double ol = Math.Sqrt(ox * ox + oz * oz);
			ox /= Math.Max(1e-9, ol);
			oz /= Math.Max(1e-9, ol);
			Point(road, k, f, 0, 0.0, out double cx, out double cz, out y);
			double off = side * HalfAt(road, at) + (side == 0 ? 0.0 : side * beyond);
			// The arm's left, looking out: the way out turned a quarter anticlockwise.
			x = cx - oz * off + ox * u;
			z = cz + ox * off + oz * u;
		}

		/// <summary>
		/// Where arm a's left edge meets arm b's right edge (b next round from a), nearest the place: the distances along each from
		/// its end (negative behind the place, for arms more than half round apart) and the point. False if they do not meet within
		/// <see cref="HubAhead"/> out or <see cref="HubBehind"/> back.
		/// </summary>
		private static bool EdgesMeet(Road a, double aAt, int aDir, Road b, double bAt, int bDir, out double ua, out double ub, out double x, out double z)
		{
			ua = ub = x = z = 0.0;
			int count = (int)((HubAhead + HubBehind) / 2.0) + 1;
			double[] axs = new double[count], azs = new double[count], bxs = new double[count], bzs = new double[count];
			for (int k = 0; k < count; k++)
			{
				double u = -HubBehind + 2.0 * k;
				ArmEdge(a, aAt, aDir, u, 1, out axs[k], out azs[k], out double _);
				ArmEdge(b, bAt, bDir, u, -1, out bxs[k], out bzs[k], out double _);
			}
			double best = double.MaxValue;
			for (int i = 0; i + 1 < count; i++)
			{
				double minX = Math.Min(axs[i], axs[i + 1]), maxX = Math.Max(axs[i], axs[i + 1]), minZ = Math.Min(azs[i], azs[i + 1]), maxZ = Math.Max(azs[i], azs[i + 1]);
				for (int j = 0; j + 1 < count; j++)
				{
					if (Math.Max(bxs[j], bxs[j + 1]) < minX || Math.Min(bxs[j], bxs[j + 1]) > maxX || Math.Max(bzs[j], bzs[j + 1]) < minZ || Math.Min(bzs[j], bzs[j + 1]) > maxZ)
					{
						continue;
					}
					if (!Segments.Cross(axs[i], azs[i], axs[i + 1], azs[i + 1], bxs[j], bzs[j], bxs[j + 1], bzs[j + 1], out double t, out double w))
					{
						continue;
					}
					double pa = -HubBehind + 2.0 * (i + t), pb = -HubBehind + 2.0 * (j + w);
					if (Math.Abs(pa) + Math.Abs(pb) < best)
					{
						best = Math.Abs(pa) + Math.Abs(pb);
						ua = pa;
						ub = pb;
						x = axs[i] + (axs[i + 1] - axs[i]) * t;
						z = azs[i] + (azs[i + 1] - azs[i]) * t;
					}
				}
			}
			return best < double.MaxValue;
		}

		/// <summary>
		/// Whether a paved road that is not one of the arms, and does not end on one (it meets that arm as at any junction, cut at its
		/// edge), has its paving on the plate (an outline point well inside it, or a sample of its line inside the outline): it passes
		/// across the place, and the two surfaces would overlap at different heights.
		/// </summary>
		private static bool Crossed(List<(int r, double at, int dir, double angle)> arms, double[] xs, double[] zs, double x, double z)
		{
			foreach (int o in segments.RoadsNear(x, z, HubMost + 40.0))
			{
				Road road = Roads[o];
				if (arms.Exists(a => a.r == o) || Unpaved(road.Kind) || road.Kind >= RoadKind.Rally || OnArm(arms, road, 0) || OnArm(arms, road, road.Count - 1))
				{
					continue;
				}
				for (int k = 0; k < xs.Length; k++)
				{
					if (segments.Nearest(o, xs[k], zs[k], road.Half, out double d, out int _, out double _) && d < road.Half - 1.0)
					{
						return true;
					}
				}
				for (int k = 0; k < road.Count; k++)
				{
					if (Math.Abs(road.X[k] - x) < HubMost + 40.0 && Math.Abs(road.Z[k] - z) < HubMost + 40.0 && Inside(xs, zs, road.X[k], road.Z[k]))
					{
						return true;
					}
				}
			}
			return false;
		}

		/// <summary>Whether sample k of the road is on the paving of one of the arms.</summary>
		private static bool OnArm(List<(int r, double at, int dir, double angle)> arms, Road road, int k)
		{
			foreach (var arm in arms)
			{
				Road other = Roads[arm.r];
				if (segments.Nearest(arm.r, road.X[k], road.Z[k], other.Half + 1.0, out double d, out int _, out double _) && d < other.Half + 1.0)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Whether (x, z) is inside the closed outline (crossings of a ray to +x).</summary>
		private static bool Inside(double[] xs, double[] zs, double x, double z)
		{
			bool inside = false;
			for (int i = 0, j = xs.Length - 1; i < xs.Length; j = i++)
			{
				if ((zs[i] > z) != (zs[j] > z) && x < xs[j] + (xs[i] - xs[j]) * (z - zs[j]) / (zs[i] - zs[j]))
				{
					inside = !inside;
				}
			}
			return inside;
		}

		/// <summary>Whether the closed outline crosses itself nowhere (no two edges but neighbours meet).</summary>
		private static bool Simple(double[] xs, double[] zs)
		{
			int m = xs.Length;
			if (m < 3)
			{
				return false;
			}
			for (int i = 0; i < m; i++)
			{
				int i1 = (i + 1) % m;
				for (int j = i + 2; j < m; j++)
				{
					int j1 = (j + 1) % m;
					if (j1 == i)
					{
						continue;
					}
					if (Segments.Cross(xs[i], zs[i], xs[i1], zs[i1], xs[j], zs[j], xs[j1], zs[j1], out double _, out double _))
					{
						return false;
					}
				}
			}
			return true;
		}

		/// <summary>
		/// Once every road is final: the hubs' outline points on the arms put on their drawn edges (heights and all), the corners'
		/// curves given heights between the arm points either side, and the plates cut into triangles.
		/// </summary>
		private static void FinishHubs()
		{
			foreach (Hub hub in Hubs)
			{
				int m = hub.PX.Length;
				for (int k = 0; k < m; k++)
				{
					if (hub.VArm[k] >= 0)
					{
						int i = hub.VArm[k];
						ArmEdge(Roads[hub.Arm[i]], hub.At[i], hub.Dir[i], hub.VU[k], hub.VSide[k], out hub.PX[k], out hub.PZ[k], out hub.PY[k]);
					}
				}
				// A run of curve points takes its height along its length between the arm points at its ends.
				for (int k = 0; k < m; k++)
				{
					if (hub.VArm[k] >= 0 || hub.VArm[(k + m - 1) % m] < 0)
					{
						continue;
					}
					int a = (k + m - 1) % m, b = k;
					while (hub.VArm[b] < 0)
					{
						b = (b + 1) % m;
					}
					double total = 0.0;
					for (int p = a; p != b; p = (p + 1) % m)
					{
						int q = (p + 1) % m;
						total += Math.Sqrt((hub.PX[q] - hub.PX[p]) * (hub.PX[q] - hub.PX[p]) + (hub.PZ[q] - hub.PZ[p]) * (hub.PZ[q] - hub.PZ[p]));
					}
					double along = 0.0;
					for (int p = a; p != b; p = (p + 1) % m)
					{
						int q = (p + 1) % m;
						along += Math.Sqrt((hub.PX[q] - hub.PX[p]) * (hub.PX[q] - hub.PX[p]) + (hub.PZ[q] - hub.PZ[p]) * (hub.PZ[q] - hub.PZ[p]));
						if (q != b)
						{
							hub.PY[q] = hub.PY[a] + (hub.PY[b] - hub.PY[a]) * along / Math.Max(1e-9, total);
						}
					}
				}
				hub.MinX = hub.MinZ = double.MaxValue;
				hub.MaxX = hub.MaxZ = double.MinValue;
				for (int k = 0; k < m; k++)
				{
					hub.MinX = Math.Min(hub.MinX, hub.PX[k]);
					hub.MaxX = Math.Max(hub.MaxX, hub.PX[k]);
					hub.MinZ = Math.Min(hub.MinZ, hub.PZ[k]);
					hub.MaxZ = Math.Max(hub.MaxZ, hub.PZ[k]);
				}
				hub.Tris = EarClip(hub.PX, hub.PZ);
			}
		}

		/// <summary>
		/// The triangles of an anticlockwise simple outline, cut off one ear at a time (the first in order that has no other point in
		/// it and, while there is one, is not all but flat: no slivers along the arms' edges); what is left if none is fanned from its
		/// first point.
		/// </summary>
		private static int[] EarClip(double[] xs, double[] zs)
		{
			List<int> left = new List<int>();
			for (int k = 0; k < xs.Length; k++)
			{
				left.Add(k);
			}
			List<int> tris = new List<int>();
			int guard = 0;
			double flat = 0.02;
			while (left.Count > 3 && guard < xs.Length * xs.Length)
			{
				guard++;
				bool cut = false;
				for (int k = 0; k < left.Count; k++)
				{
					int a = left[(k + left.Count - 1) % left.Count], b = left[k], c = left[(k + 1) % left.Count];
					// Not an ear that is all but flat (three points about in a line, along an arm's edge): a sliver.
					double cross = (xs[b] - xs[a]) * (zs[c] - zs[a]) - (zs[b] - zs[a]) * (xs[c] - xs[a]);
					double ab = Math.Sqrt((xs[b] - xs[a]) * (xs[b] - xs[a]) + (zs[b] - zs[a]) * (zs[b] - zs[a]));
					double bc = Math.Sqrt((xs[c] - xs[b]) * (xs[c] - xs[b]) + (zs[c] - zs[b]) * (zs[c] - zs[b]));
					if (cross <= flat * ab * bc || cross <= 1e-12)
					{
						continue;
					}
					bool empty = true;
					foreach (int p in left)
					{
						if (p != a && p != b && p != c && InTriangle(xs[p], zs[p], xs[a], zs[a], xs[b], zs[b], xs[c], zs[c]))
						{
							empty = false;
							break;
						}
					}
					if (!empty)
					{
						continue;
					}
					tris.Add(a);
					tris.Add(b);
					tris.Add(c);
					left.RemoveAt(k);
					cut = true;
					break;
				}
				if (!cut && flat > 0.0)
				{
					// Only flat ears left: any will do.
					flat = 0.0;
				}
				else if (!cut)
				{
					break;
				}
			}
			// What could not be cut (a sliver) is fanned from its first point.
			for (int k = 1; k + 1 < left.Count; k++)
			{
				tris.Add(left[0]);
				tris.Add(left[k]);
				tris.Add(left[k + 1]);
			}
			return tris.ToArray();
		}

		private static bool InTriangle(double x, double z, double ax, double az, double bx, double bz, double cx, double cz)
		{
			double d1 = (bx - ax) * (z - az) - (bz - az) * (x - ax);
			double d2 = (cx - bx) * (z - bz) - (cz - bz) * (x - bx);
			double d3 = (ax - cx) * (z - cz) - (az - cz) * (x - cx);
			return d1 >= 0.0 && d2 >= 0.0 && d3 >= 0.0;
		}

		/// <summary>
		/// The point <paramref name="beyond"/> out from outline point k of a hub (one on an arm's edge: across the arm, as the arm's
		/// own verge runs), and whether it has a way out of its own (false for a curve's point: the caller takes it from the outline).
		/// </summary>
		internal static bool HubOut(Hub hub, int k, double beyond, out double x, out double z)
		{
			x = z = 0.0;
			if (hub.VArm[k] < 0)
			{
				return false;
			}
			int i = hub.VArm[k];
			ArmEdge(Roads[hub.Arm[i]], hub.At[i], hub.Dir[i], hub.VU[k], hub.VSide[k], out x, out z, out double _, beyond);
			return true;
		}

		/// <summary>The piece of an arm's road at its cut and the road's side for the arm's <paramref name="side"/> (for the verge or sidewalk there).</summary>
		internal static void HubArmPiece(Hub hub, int arm, int side, out Road road, out int piece, out int roadSide)
		{
			road = Roads[hub.Arm[arm]];
			Locate(road, hub.At[arm] + hub.Dir[arm] * hub.Cut[arm], out piece, out double _);
			roadSide = hub.Dir[arm] * side;
		}

		/// <summary>The hub plate's surface (from sea level) at (x, z), if a plate is there.</summary>
		internal static bool OnHub(double x, double z, out double y)
		{
			y = 0.0;
			foreach (Hub hub in Hubs)
			{
				if (hub.Tris == null || x < hub.MinX || x > hub.MaxX || z < hub.MinZ || z > hub.MaxZ)
				{
					continue;
				}
				int[] t = hub.Tris;
				for (int k = 0; k + 2 < t.Length; k += 3)
				{
					double ax = hub.PX[t[k]], az = hub.PZ[t[k]], bx = hub.PX[t[k + 1]], bz = hub.PZ[t[k + 1]], cx = hub.PX[t[k + 2]], cz = hub.PZ[t[k + 2]];
					double det = (bx - ax) * (cz - az) - (cx - ax) * (bz - az);
					if (Math.Abs(det) < 1e-12)
					{
						continue;
					}
					double u = ((x - ax) * (cz - az) - (cx - ax) * (z - az)) / det;
					double v = ((bx - ax) * (z - az) - (x - ax) * (bz - az)) / det;
					if (u >= -1e-9 && v >= -1e-9 && u + v <= 1.0 + 1e-9)
					{
						y = hub.PY[t[k]] + (hub.PY[t[k + 1]] - hub.PY[t[k]]) * u + (hub.PY[t[k + 2]] - hub.PY[t[k]]) * v;
						return true;
					}
				}
			}
			return false;
		}

		/// <summary>Whether roads a and b are arms of one hub and (x, z) is within its reach (so neither is cut for the other there).</summary>
		private static bool HubMates(int a, int b, double x, double z)
		{
			foreach (Hub hub in Hubs)
			{
				double dx = x - hub.X, dz = z - hub.Z;
				if (dx * dx + dz * dz > hub.Reach * hub.Reach || Array.IndexOf(hub.Arm, a) < 0 || Array.IndexOf(hub.Arm, b) < 0)
				{
					continue;
				}
				return true;
			}
			return false;
		}

		/// <summary>Each hub's arms cut where the plate takes over (no mouth flare: the plate's corners are the curve).</summary>
		private static void HubCuts()
		{
			foreach (Hub hub in Hubs)
			{
				for (int i = 0; i < hub.Arm.Length; i++)
				{
					Road road = Roads[hub.Arm[i]];
					double length = road.S[road.Count - 1];
					// A road through the place: one cut from its arm back to its arm on (taken once, at the arm on).
					int back = -1;
					for (int j = 0; j < hub.Arm.Length; j++)
					{
						back = j != i && hub.Arm[j] == hub.Arm[i] ? j : back;
					}
					if (back >= 0 && hub.Dir[i] < 0)
					{
						continue;
					}
					double lo = back >= 0 ? hub.At[i] - hub.Cut[back] : hub.Dir[i] > 0 ? -1.0 : hub.At[i] - hub.Cut[i];
					double hi = back >= 0 || hub.Dir[i] > 0 ? hub.At[i] + hub.Cut[i] : length + 1.0;
					Gap gap = new Gap { C0 = lo, C1 = hi, Hub = true };
					gap.L0 = gap.R0 = gap.C0;
					gap.L1 = gap.R1 = gap.C1;
					road.Gaps.Add(gap);
					road.Gaps.Sort((p, q) => p.C0.CompareTo(q.C0));
				}
			}
		}

		/// <summary>
		/// After its cuts, the drawn road is held to its class's grade, with some leeway (<see cref="Leeway"/>): the samples in a cut
		/// and either side of it, where it meets the other road, and bridge decks over water stay where they are.
		/// </summary>
		private static void Regrade(Road road)
		{
			int n = road.Count;
			bool[] fixedAt = new bool[n];
			for (int k = 0; k < n; k++)
			{
				fixedAt[k] = road.Over[k] || !Shown(road, road.S[k]) || (road.Met != null && road.Met[k]);
			}
			for (int i = 1; i < n; i++)
			{
				if (!fixedAt[i])
				{
					double rise = Leeway(road, i - 1) * (road.S[i] - road.S[i - 1]);
					road.Y[i] = Math.Max(road.Y[i - 1] - rise, Math.Min(road.Y[i - 1] + rise, road.Y[i]));
				}
			}
			for (int i = n - 2; i >= 0; i--)
			{
				if (!fixedAt[i])
				{
					double rise = Leeway(road, i) * (road.S[i + 1] - road.S[i]);
					road.Y[i] = Math.Max(road.Y[i + 1] - rise, Math.Min(road.Y[i + 1] + rise, road.Y[i]));
				}
			}
		}

		/// <summary>
		/// The steepest grade piece i of a road with cuts may have: half as much again as its class's in a cut's apron, three quarters
		/// more for a street or lane (a short pitch where it meets the other road, as real lanes have: one coming off a bridge onto a
		/// street on the floodplain needs it), a quarter more elsewhere.
		/// </summary>
		internal static double Leeway(Road road, int i)
		{
			double grade = Classes[(int)road.Kind].Grade;
			foreach (Gap g in road.Gaps)
			{
				if (road.S[i] < Math.Max(g.L1, g.R1) + Apron + Step && road.S[i + 1] > Math.Min(g.L0, g.R0) - Apron - Step)
				{
					return grade * (road.Kind >= RoadKind.Street ? 1.75 : 1.5);
				}
			}
			return grade * 1.25;
		}

		/// <summary>The cut in samples a to b of road r, if its centre line is on another road there (see <see cref="Junctions"/>).</summary>
		private static void Cut(int r, Road road, int a, int b)
		{
			// The centre line's stretches on the others: a short road with both ends on other roads has two in one run of samples,
			// each cut on its own (taken as one stretch from the first to the last, the whole road was cut out).
			List<(double c0, double c1)> stretches = new List<(double, double)>();
			double c0 = double.NaN, c1 = double.NaN;
			for (double s = road.S[a]; s <= road.S[b] + 1e-9; s += 0.5)
			{
				if (OnOther(r, road, s) < 0)
				{
					continue;
				}
				if (!double.IsNaN(c1) && s - c1 > 2.0 * FlareLength)
				{
					stretches.Add((c0, c1));
					c0 = double.NaN;
				}
				c0 = double.IsNaN(c0) ? s : c0;
				c1 = s;
			}
			if (double.IsNaN(c0))
			{
				Cut(r, road, a, b, double.NaN, double.NaN);
				return;
			}
			stretches.Add((c0, c1));
			for (int j = 0; j < stretches.Count; j++)
			{
				(double s0, double s1) = stretches[j];
				// Each cut keeps to its own side of the middle between it and the next, so its edges' cuts are its own.
				double low = j > 0 ? (stretches[j - 1].c1 + s0) * 0.5 : 0.0;
				double high = j + 1 < stretches.Count ? (s1 + stretches[j + 1].c0) * 0.5 : road.S[road.Count - 1];
				// The samples round this stretch only.
				int sa = a, sb = b;
				while (sa + 1 < b && road.S[sa + 1] < s0)
				{
					sa++;
				}
				while (sb - 1 > a && road.S[sb - 1] > s1)
				{
					sb--;
				}
				Cut(r, road, sa, sb, s0, s1, low, high);
			}
			// Between two cuts an edge may still run on the other road (a short street alongside another): brought under its surface
			// there, as a road passing close by one is.
			for (int j = 0; j + 1 < stretches.Count; j++)
			{
				int sa = a, sb = b;
				while (sa + 1 < b && road.S[sa + 1] <= stretches[j].c1)
				{
					sa++;
				}
				while (sb - 1 > a && road.S[sb - 1] >= stretches[j + 1].c0)
				{
					sb--;
				}
				Cut(r, road, sa, sb, double.NaN, double.NaN);
			}
		}

		/// <summary>
		/// The cut in samples a to b of road r whose centre line is on another road from c0 to c1 (NaN: only its edges reach one), its
		/// edges' cuts kept between <paramref name="low"/> and <paramref name="high"/> along the road.
		/// </summary>
		private static void Cut(int r, Road road, int a, int b, double c0, double c1, double low = 0.0, double high = double.MaxValue)
		{
			int n = road.Count;
			double length = road.S[n - 1];
			List<int> others = new List<int>();
			if (!double.IsNaN(c0))
			{
				for (double s = c0; s <= c1 + 1e-9; s += 0.5)
				{
					int o = OnOther(r, road, s);
					if (o >= 0 && !others.Contains(o))
					{
						others.Add(o);
					}
				}
			}
			if (double.IsNaN(c0))
			{
				// Only an edge runs onto another road (passing close by it): not cut, but brought just under its surface there.
				double e0 = double.NaN, e1 = double.NaN;
				for (int side = -1; side <= 1; side += 2)
				{
					for (double s = road.S[a]; s <= road.S[b] + 1e-9; s += 0.5)
					{
						Edge(road, s, side, 0.0, out double ex, out double ez, out double _);
						int o = segments.Paving(ex, ez, r, road.Kind, r, 0.0, out double _);
						if (o >= 0)
						{
							if (!others.Contains(o))
							{
								others.Add(o);
							}
							e0 = double.IsNaN(e0) ? s : Math.Min(e0, s);
							e1 = double.IsNaN(e1) ? s : Math.Max(e1, s);
						}
					}
				}
				if (!double.IsNaN(e0))
				{
					Level(road, others, e0 - 0.5, e1 + 0.5, null);
				}
				return;
			}
			// The ends of the stretch exactly (to a hundredth), so the drawn surface stops at the other's edge, not up to half a unit on it.
			c0 = Boundary(r, road, c0, Math.Max(road.S[a], c0 - 0.5));
			c1 = Boundary(r, road, c1, Math.Min(road.S[b], c1 + 0.5));
			bool start = c0 <= road.S[a] + 1e-9 && a == 0, end = c1 >= road.S[b] - 0.5 && b == n - 1;
			Gap gap = new Gap { C0 = start ? -1.0 : c0, C1 = end ? length + 1.0 : c1 };
			// A cut next to one already made (two roads met at one place) is one cut.
			foreach (Gap g in road.Gaps)
			{
				if (gap.C0 < g.C1 + 2.0 * FlareLength && gap.C1 > g.C0 - 2.0 * FlareLength)
				{
					g.C0 = Math.Min(g.C0, gap.C0);
					g.C1 = Math.Max(g.C1, gap.C1);
					road.Gaps.Remove(g);
					gap = g;
					break;
				}
			}
			gap.L0 = gap.R0 = gap.C0;
			gap.L1 = gap.R1 = gap.C1;
			road.Gaps.Add(gap);
			road.Gaps.Sort((p, q) => p.C0.CompareTo(q.C0));

			// Each edge is cut where it runs onto any of the others' paving (a quarter unit inside their edge, so no ground shows between):
			// its own run onto it next to the centre line's. The slant between the two edges' cuts (a fan) then follows the other road's
			// edge. (Cutting an edge where the centre line ran on, if sooner, left a wedge of ground in every mouth met at a slant: the
			// late edge stopped short of the other road by up to the road's width.) Whatever of the road runs on under the other road
			// past the slant is drawn under its surface (see Level). An edge that never reaches the other's paving (it ends within this
			// road's width) is cut with the centre line.
			double window = 3.0 * (road.Half + Flare) + FlareLength;
			double first = Math.Max(Math.Max(0.0, low), gap.C0 - window), last = Math.Min(Math.Min(length, high), gap.C1 + window);
			// Each edge's cut (right, left), and whether the edge reaches the other's paving at all.
			double[] los = new double[2], his = new double[2];
			bool[] touched = new bool[2];
			for (int side = -1; side <= 1; side += 2)
			{
				double e0 = double.NaN, e1 = double.NaN;
				if (OnEdge(r, road, side, gap.C0, others))
				{
					e0 = gap.C0;
					while (e0 - 0.25 >= first && OnEdge(r, road, side, e0 - 0.25, others))
					{
						e0 -= 0.25;
					}
				}
				else
				{
					// Not past a slant as long as the road is wide (a mouth at 25 degrees), so another junction along is not taken for it.
					double reachOn = Math.Min(last, gap.C1 + 2.0 * (road.Half + Flare));
					for (double s = gap.C0 + 0.25; s <= reachOn + 1e-9; s += 0.25)
					{
						if (OnEdge(r, road, side, s, others))
						{
							e0 = s;
							break;
						}
					}
				}
				if (!double.IsNaN(e0))
				{
					// On from the later of the run's start and the centre line's end, to where the edge leaves the paving.
					e1 = Math.Max(e0, Math.Min(gap.C1, last));
					if (OnEdge(r, road, side, e1, others))
					{
						while (e1 + 0.25 <= last + 1e-9 && OnEdge(r, road, side, e1 + 0.25, others))
						{
							e1 += 0.25;
						}
						e1 += 0.25;
					}
					else
					{
						// Back to the last point of the run that started at e0.
						double s = e0;
						while (s + 0.25 <= e1 && OnEdge(r, road, side, s + 0.25, others))
						{
							s += 0.25;
						}
						e1 = s + 0.25;
					}
				}
				int at = side > 0 ? 1 : 0;
				touched[at] = !double.IsNaN(e0);
				los[at] = touched[at] ? e0 : gap.C0;
				his[at] = touched[at] ? Math.Max(e1, e0) : gap.C1;
			}
			// An edge that never reaches the other road's paving (it passes by the other's square end) is cut on the line through the
			// other edge's cut and the centre line's, carried on across the road: that line is the other road's end or edge.
			for (int at = 0; at < 2; at++)
			{
				if (!touched[at] && touched[1 - at])
				{
					los[at] = gap.C0 < 0.0 ? gap.C0 : 2.0 * gap.C0 - los[1 - at];
					his[at] = gap.C1 > length ? gap.C1 : 2.0 * gap.C1 - his[1 - at];
					if (his[at] < los[at])
					{
						his[at] = los[at] = gap.C0 < 0.0 ? his[at] : gap.C1 > length ? los[at] : (gap.C0 + gap.C1) * 0.5;
					}
				}
			}
			for (int at = 0; at < 2; at++)
			{
				los[at] = Math.Max(los[at], Math.Min(gap.C0, low));
				his[at] = Math.Max(los[at], Math.Min(his[at], Math.Max(gap.C1, high)));
			}
			// The full width never starts while the centre line is still on the other road (both edges leave it first where its edge
			// bulges, as round a bend): the later edge's cut is put out to the centre line's.
			if (Math.Max(his[0], his[1]) < gap.C1)
			{
				his[his[0] > his[1] ? 0 : 1] = gap.C1;
			}
			if (Math.Min(los[0], los[1]) > gap.C0)
			{
				los[los[0] < los[1] ? 0 : 1] = gap.C0;
			}
			gap.R1 = end ? length + 1.0 : his[0];
			gap.L1 = end ? length + 1.0 : his[1];
			gap.R0 = start ? -1.0 : Math.Min(los[0], gap.R1);
			gap.L0 = start ? -1.0 : Math.Min(los[1], gap.L1);

			Level(road, others, Math.Min(gap.L0, gap.R0), Math.Max(gap.L1, gap.R1), gap);
		}

		/// <summary>
		/// The apron round a cut from <paramref name="from"/> to <paramref name="to"/> (where the road is not drawn): inside it the road's
		/// heights and cross-fall are those that meet the surface of the <paramref name="others"/> at its edges, a little under it;
		/// beyond it, the difference that made at the last sample inside fades over <see cref="Apron"/>, so the road keeps its own grade
		/// (holding it level with the other road out to the apron's end steepened it). Then the sample inside next to each end of the
		/// cut is set so the drawn surface, which starts between it and the first sample out, meets the other's surface at the cut's
		/// corners and is nowhere above it.
		/// </summary>
		private static void Level(Road road, List<int> others, double from, double to, Gap gap)
		{
			int n = road.Count;
			double[] own = (double[])road.Y.Clone();
			if (gap != null)
			{
				// The samples either side of a cut meet the other's surface too: a cut's slant runs into the piece between the first
				// sample in it and the last one out, whose surface then lies wholly on the other's (when only the sample in met it, the
				// mouth's surface along the slant fell up to a unit under the other road's: a step at the seam).
				for (int k = n - 1; k >= 0; k--)
				{
					if (road.S[k] < from)
					{
						from = road.S[k];
						break;
					}
				}
				for (int k = 0; k < n; k++)
				{
					if (road.S[k] > to)
					{
						to = road.S[k];
						break;
					}
				}
			}
			int first = -1, last = -1;
			for (int k = 0; k < n; k++)
			{
				if (road.S[k] >= from && road.S[k] <= to && Meet(road, others, road.S[k], out double y, out double tilt))
				{
					road.Y[k] = y;
					road.Tilt[k] = tilt;
					if (gap != null)
					{
						road.Met ??= new bool[n];
						road.Met[k] = true;
					}
				}
				if (road.S[k] < from)
				{
					first = k;
				}
				if (road.S[k] > to && last < 0)
				{
					last = k;
				}
			}
			for (int end = 0; end < 2; end++)
			{
				int k0 = end == 0 ? first : last;
				int kh = end == 0 ? first + 1 : last - 1;
				if (k0 < 0 || kh < 0 || kh >= n || !Meet(road, others, road.S[kh], out double y, out double tilt))
				{
					continue;
				}
				double lift = y - own[kh];
				for (int k = k0; k >= 0 && k < n; k += end == 0 ? -1 : 1)
				{
					double fade = 1.0 - Noise.Step(0.0, 1.0, Math.Abs(road.S[k] - road.S[kh]) / Apron);
					if (fade <= 0.0 || JointEnd(road, k))
					{
						break;
					}
					road.Y[k] += lift * fade;
					road.Tilt[k] = tilt * fade;
				}
				// The cut's corners (each edge's own cut) on the line from the sample inside to the first one out.
				if (gap == null || road.S[kh] < from || road.S[kh] > to)
				{
					continue;
				}
				double[] corners = end == 0 ? new[] { gap.L0, gap.R0 } : new[] { gap.L1, gap.R1 };
				foreach (double c in corners)
				{
					double u = (c - road.S[kh]) / (road.S[k0] - road.S[kh]);
					if (u <= 0.0 || u >= 1.0 || !Meet(road, others, c, out double at, out double meet))
					{
						continue;
					}
					// Both edges, with the cross-fall the surface has there (between the two samples') against the one that meets.
					double half = HalfAt(road, c);
					double drawn = road.Tilt[kh] * (1.0 - u) + road.Tilt[k0] * u;
					double centre = at - Math.Abs(meet - drawn) * half;
					// Mostly by the sample inside, at most a unit under where it was (a corner close to the sample out would take it far
					// down); the rest by the sample out, at most 0.6, so the road keeps near its grade.
					road.Y[kh] = Math.Max(road.Y[kh] - 1.0, Math.Min(road.Y[kh], (centre - road.Y[k0] * u) / (1.0 - u)));
					if (!JointEnd(road, k0))
					{
						road.Y[k0] = Math.Max(road.Y[k0] - 0.6, Math.Min(road.Y[k0], (centre - road.Y[kh] * (1.0 - u)) / u));
					}
				}
			}
		}

		/// <summary>
		/// Whether sample k is an end of the road joined to another road's end (<see cref="Joints"/>). Its height and cross-fall are the
		/// joint's, shared with the other road, so a cut's apron leaves it alone: a cut within a sample of the joint (a short lane on
		/// from a farm lying along two other lanes, at (-7285, 1107)) faded its lift and cross-fall onto it, and the two roads' end
		/// edges stood 0.04 apart (meshcheck joints).
		/// </summary>
		private static bool JointEnd(Road road, int k)
		{
			return (k == 0 && road.Joined0) || (k == road.Count - 1 && road.Joined1);
		}

		/// <summary>
		/// The height and cross-fall the road would have at distance <paramref name="s"/> along it to meet the surface of the
		/// <paramref name="others"/> at its edges, just under it.
		/// </summary>
		private static bool Meet(Road road, List<int> others, double s, out double y, out double tilt)
		{
			y = tilt = 0.0;
			double half = HalfAt(road, s);
			Locate(road, s, out int i, out double t);
			Side(road, i, out double ax, out double az);
			Side(road, i + 1, out double bx, out double bz);
			double sx = ax * (1.0 - t) + bx * t, sz = az * (1.0 - t) + bz * t;
			double len = Math.Sqrt(sx * sx + sz * sz);
			sx /= Math.Max(1e-9, len);
			sz /= Math.Max(1e-9, len);
			Centre(road, i, t, out double cx, out double cz);
			if (!Surface(others, cx + sx * half, cz + sz * half, out double left) || !Surface(others, cx - sx * half, cz - sz * half, out double right))
			{
				return false;
			}
			tilt = Math.Max(-0.08, Math.Min(0.08, (left - right) / (2.0 * half)));
			// Where the cross-fall is held to 8%, the side that wanted more is not left standing over the road it meets: both edges at
			// or under theirs (the lower one meets; the other road's surface stands a little over this one's on the far side).
			y = Math.Min(left - tilt * half, right + tilt * half) - MouthDrop - Top(road.Kind);
			return true;
		}

		/// <summary>
		/// Whether road r's edge on <paramref name="side"/> at distance <paramref name="s"/> along it is on the paving of a road drawn
		/// over it (a quarter unit inside that road's edge); that road is added to <paramref name="others"/>.
		/// </summary>
		private static bool OnEdge(int r, Road road, int side, double s, List<int> others)
		{
			Edge(road, s, side, 0.0, out double ex, out double ez, out double _);
			int o = segments.Paving(ex, ez, r, road.Kind, r, 0.25, out double _);
			if (o < 0)
			{
				return false;
			}
			if (!others.Contains(o))
			{
				others.Add(o);
			}
			return true;
		}

		/// <summary>The road drawn over road r's centre line at distance <paramref name="s"/> along it, or -1.</summary>
		private static int OnOther(int r, Road road, double s)
		{
			Locate(road, s, out int i, out double t);
			Centre(road, i, t, out double cx, out double cz);
			return segments.Paving(cx, cz, r, road.Kind, r, 0.0, out double _);
		}

		/// <summary>Between <paramref name="inside"/> (on another road) and <paramref name="outside"/>, where road r's centre line leaves it.</summary>
		private static double Boundary(int r, Road road, double inside, double outside)
		{
			if (OnOther(r, road, outside) >= 0)
			{
				return outside;
			}
			for (int k = 0; k < 6; k++)
			{
				double mid = (inside + outside) * 0.5;
				if (OnOther(r, road, mid) >= 0)
				{
					inside = mid;
				}
				else
				{
					outside = mid;
				}
			}
			return inside;
		}

		/// <summary>The surface (road line plus its <see cref="Top"/>) of the nearest of <paramref name="others"/> to (x, z), level across it.</summary>
		private static bool Surface(List<int> others, double x, double z, out double y)
		{
			y = 0.0;
			double best = double.MaxValue;
			foreach (int o in others)
			{
				if (segments.Nearest(o, x, z, 80.0, out double d, out int k, out double t) && d - Roads[o].Half < best)
				{
					// With the other's own cross-fall, if it is in a mouth itself, out to its drawn edge.
					Road other = Roads[o];
					double sx = other.X[k + 1] - other.X[k], sz = other.Z[k + 1] - other.Z[k];
					double sl = Math.Sqrt(sx * sx + sz * sz);
					double across = sl > 0.0 ? ((z - other.Z[k]) * sx - (x - other.X[k]) * sz) / sl : 0.0;
					double half = HalfAt(other, other.S[k] + (other.S[k + 1] - other.S[k]) * t);
					double tilt = other.Tilt == null ? 0.0 : other.Tilt[k] + (other.Tilt[k + 1] - other.Tilt[k]) * t;
					best = d - other.Half;
					y = other.Y[k] + (other.Y[k + 1] - other.Y[k]) * t + Top(other.Kind) + tilt * Math.Max(-half, Math.Min(half, across));
				}
			}
			return best < double.MaxValue;
		}

		/// <summary>
		/// Marks the samples within reach of a bridge (the widest bank and more), whose banks <see cref="Ground"/> keeps out of the river;
		/// and notes how much of each piece is drawn, for the ground's beds.
		/// </summary>
		private static void Abutments()
		{
			List<(double t0, double t1)> spans = new List<(double, double)>();
			foreach (Road road in Roads)
			{
				int n = road.Count;
				road.From = new double[n - 1];
				road.To = new double[n - 1];
				for (int i = 0; i + 1 < n; i++)
				{
					Spans(road, i, spans, false);
					road.From[i] = spans.Count > 0 ? spans[0].t0 : 0.0;
					road.To[i] = spans.Count > 0 ? spans[spans.Count - 1].t1 : 1.0;
				}
				road.Abut = new bool[n];
				int reach = (int)Math.Ceiling(Reach(road) / Step) + 2;
				for (int k = 0; k < n; k++)
				{
					if (!road.Bridge[k])
					{
						continue;
					}
					for (int j = Math.Max(0, k - reach); j <= Math.Min(n - 1, k + reach); j++)
					{
						road.Abut[j] = true;
					}
				}
			}
		}

		// ---- the drawn surface -------------------------------------------------------------------------------------

		/// <summary>The piece (sample i to i + 1) and fraction along it at distance <paramref name="s"/> along the road.</summary>
		internal static void Locate(Road road, double s, out int i, out double t)
		{
			int n = road.Count;
			int lo = 0, hi = n - 1;
			while (hi - lo > 1)
			{
				int mid = (lo + hi) / 2;
				if (road.S[mid] <= s)
				{
					lo = mid;
				}
				else
				{
					hi = mid;
				}
			}
			i = Math.Min(lo, n - 2);
			double len = road.S[i + 1] - road.S[i];
			t = len > 0.0 ? Math.Max(0.0, Math.Min(1.0, (s - road.S[i]) / len)) : 0.0;
		}

		private static void Centre(Road road, int i, double t, out double x, out double z)
		{
			x = road.X[i] * (1.0 - t) + road.X[i + 1] * t;
			z = road.Z[i] * (1.0 - t) + road.Z[i + 1] * t;
		}

		/// <summary>The unit vector to the left of the road at sample k (from the direction between its neighbours).</summary>
		internal static void Side(Road road, int k, out double sx, out double sz)
		{
			int a = Math.Max(0, k - 1);
			int b = Math.Min(road.Count - 1, k + 1);
			// Where it carries on into another road, the side both take there.
			if (k == 0 && road.Joined0)
			{
				sx = road.Side0X;
				sz = road.Side0Z;
				return;
			}
			if (k == road.Count - 1 && road.Joined1)
			{
				sx = road.Side1X;
				sz = road.Side1Z;
				return;
			}
			// Round a loop's join, its first and last samples (the same point) take the same direction, so its two ends meet exactly.
			if (road.Loop && (k == 0 || k == road.Count - 1))
			{
				a = road.Count - 2;
				b = 1;
			}
			double tx = road.X[b] - road.X[a];
			double tz = road.Z[b] - road.Z[a];
			double len = Math.Sqrt(tx * tx + tz * tz);
			if (len < 1e-9)
			{
				sx = 1.0;
				sz = 0.0;
				return;
			}
			sx = -tz / len;
			sz = tx / len;
		}

		/// <summary>Half the drawn width at distance <paramref name="s"/> along the road: its own, flaring out by a cut (a mouth).</summary>
		internal static double HalfAt(Road road, double s)
		{
			double flare = 0.0;
			foreach (Gap g in road.Gaps)
			{
				if (g.Hub)
				{
					continue;
				}
				flare = Math.Max(flare, s < g.C0 ? Bell((g.C0 - s) / FlareLength) : s > g.C1 ? Bell((s - g.C1) / FlareLength) : 1.0);
			}
			double half = road.Half + WideAt(road, s) * 0.5;
			if (road.Taper0 > 0.0)
			{
				half += (road.Taper0 - road.Half) * (1.0 - Noise.Step(0.0, TaperLength, s));
			}
			if (road.Taper1 > 0.0)
			{
				half += (road.Taper1 - road.Half) * (1.0 - Noise.Step(0.0, TaperLength, road.S[road.Count - 1] - s));
			}
			return (half + Math.Min(Flare, road.Half * 0.5) * flare) * Fade(road, s);
		}

		/// <summary>
		/// How much wider than its own the road is at distance <paramref name="s"/> along it for a left-turn bay (<see cref="TurnBays"/>):
		/// a lane over its widened stretch, eased in and out over the tapers; 0 on every other road.
		/// </summary>
		internal static double WideAt(Road road, double s)
		{
			if (road.Wide <= 0.0 || s <= road.WideA0 || s >= road.WideB1)
			{
				return 0.0;
			}
			if (s < road.WideA1)
			{
				return road.Wide * Noise.Step(road.WideA0, road.WideA1, s);
			}
			return s > road.WideB0 ? road.Wide * (1.0 - Noise.Step(road.WideB0, road.WideB1, s)) : road.Wide;
		}

		/// <summary>Half the road's paved width at distance <paramref name="s"/> along it: its own and a bay's widening (no mouth's flare).</summary>
		internal static double Widened(Road road, double s)
		{
			return road.Half + WideAt(road, s) * 0.5;
		}

		/// <summary>The same at fraction <paramref name="t"/> of piece <paramref name="k"/>.</summary>
		internal static double Widened(Road road, int k, double t)
		{
			return road.Wide <= 0.0 ? road.Half : road.Half + WideAt(road, road.S[k] + (road.S[k + 1] - road.S[k]) * t) * 0.5;
		}

		/// <summary>The flare's shape: full at the other road's edge, curving in to nothing (a kerb's radius, roughly).</summary>
		private static double Bell(double u)
		{
			return u >= 1.0 ? 0.0 : (1.0 - u) * (1.0 - u);
		}

		/// <summary>
		/// A point of the drawn surface on piece i at fraction t: <paramref name="side"/> 1 the left edge, -1 the right, 0 the centre (or
		/// a fraction of the way), pushed <paramref name="beyond"/> further out; and the surface's height there (from sea level), with the
		/// cross-fall of a mouth. The same arithmetic for a sample whichever piece asks, so pieces drawn by different tiles meet exactly.
		/// </summary>
		internal static void Point(Road road, int i, double t, double side, double beyond, out double x, out double z, out double y)
		{
			Side(road, i, out double ax, out double az);
			Side(road, i + 1, out double bx, out double bz);
			double sx = ax * (1.0 - t) + bx * t, sz = az * (1.0 - t) + bz * t;
			double len = Math.Sqrt(sx * sx + sz * sz);
			if (len > 1e-9)
			{
				sx /= len;
				sz /= len;
			}
			double s = road.S[i] * (1.0 - t) + road.S[i + 1] * t;
			double off = side * HalfAt(road, s) + Math.Sign(side) * beyond;
			x = road.X[i] * (1.0 - t) + road.X[i + 1] * t + sx * off;
			z = road.Z[i] * (1.0 - t) + road.Z[i + 1] * t + sz * off;
			double tilt = road.Tilt != null ? road.Tilt[i] * (1.0 - t) + road.Tilt[i + 1] * t : 0.0;
			y = road.Y[i] * (1.0 - t) + road.Y[i + 1] * t + Top(road.Kind) + tilt * side * HalfAt(road, s);
		}

		/// <summary>The drawn edge's point at distance <paramref name="s"/> along the road (see <see cref="Point"/>).</summary>
		internal static void Edge(Road road, double s, int side, double beyond, out double x, out double z, out double y)
		{
			Locate(road, s, out int i, out double t);
			Point(road, i, t, side, beyond, out x, out z, out y);
		}

		/// <summary>
		/// The stretches of piece i drawn across the road's whole width, as fractions along it, into <paramref name="spans"/> (cleared
		/// first). Where one edge is cut further than the other, the rest of the cut's slant is a fan (<see cref="Fans"/>).
		/// </summary>
		internal static void Spans(Road road, int i, List<(double t0, double t1)> spans, bool hubs = true)
		{
			spans.Clear();
			double s0 = road.S[i], s1 = road.S[i + 1], len = s1 - s0;
			if (len <= 0.0)
			{
				return;
			}
			double at = s0;
			foreach (Gap g in road.Gaps)
			{
				double lo = Math.Min(g.L0, g.R0), hi = Math.Max(g.L1, g.R1);
				if ((g.Hub && !hubs) || hi <= at || lo >= s1)
				{
					continue;
				}
				if (lo > at)
				{
					spans.Add(((at - s0) / len, (lo - s0) / len));
				}
				at = Math.Max(at, hi);
			}
			if (at < s1)
			{
				spans.Add(((at - s0) / len, 1.0));
			}
		}

		/// <summary>
		/// The stretches of piece i along which the edge on <paramref name="side"/> is drawn (up to that edge's own cut, past the
		/// full-width surface into a fan), as fractions along it, into <paramref name="spans"/> (cleared first). The verge or sidewalk
		/// on that side runs along them, so it reaches the other road on the side cut later too.
		/// </summary>
		internal static void EdgeSpans(Road road, int i, int side, List<(double t0, double t1)> spans)
		{
			spans.Clear();
			double s0 = road.S[i], s1 = road.S[i + 1], len = s1 - s0;
			if (len <= 0.0)
			{
				return;
			}
			double at = s0;
			foreach (Gap g in road.Gaps)
			{
				double lo = side > 0 ? g.L0 : g.R0, hi = side > 0 ? g.L1 : g.R1;
				if (hi <= at || lo >= s1)
				{
					continue;
				}
				if (lo > at)
				{
					spans.Add(((at - s0) / len, (lo - s0) / len));
				}
				at = Math.Max(at, hi);
			}
			if (at < s1)
			{
				spans.Add(((at - s0) / len, 1.0));
			}
		}

		/// <summary>
		/// The fans that finish the cuts' slanted ends drawn by piece i: each its apex (the corner where the full-width surface ends, at
		/// distance <c>apex</c> on side <c>side</c>) and the other edge's stretch from <c>from</c> to <c>to</c> it fans over.
		/// </summary>
		internal static void Fans(Road road, int i, List<(double apex, int side, double from, double to)> fans)
		{
			fans.Clear();
			double length = road.S[road.Count - 1];
			foreach (Gap g in road.Gaps)
			{
				// Before the cut: the full width ends at the earlier of the two edges' cuts; the other edge runs on to its own.
				if (g.L0 != g.R0 && Math.Max(g.L0, g.R0) > 0.0)
				{
					double apex = Math.Min(g.L0, g.R0);
					Add(road, i, fans, apex, g.L0 < g.R0 ? 1 : -1, apex, Math.Max(g.L0, g.R0));
				}
				// After it: the full width starts at the later; the other edge starts at its own, before it.
				if (g.L1 != g.R1 && Math.Min(g.L1, g.R1) < length)
				{
					double apex = Math.Max(g.L1, g.R1);
					Add(road, i, fans, apex, g.L1 > g.R1 ? 1 : -1, Math.Min(g.L1, g.R1), apex);
				}
			}
		}

		private static void Add(Road road, int i, List<(double apex, int side, double from, double to)> fans, double apex, int side, double from, double to)
		{
			Locate(road, apex, out int ai, out double _);
			if (ai == i)
			{
				fans.Add((apex, side, Math.Max(0.0, from), Math.Min(road.S[road.Count - 1], to)));
			}
		}

		/// <summary>
		/// Whether the road's surface is drawn at (x, z), beside fraction t of piece k: outside its cuts, each running across the road
		/// from the right edge's cut to the left edge's. A road cut where it meets one drawn over it is not drawn there, so a third
		/// road meeting both there is not cut for it (at a place where several roads end together, streets were cut along a main
		/// road's stretch that was not drawn, leaving holes).
		/// </summary>
		private static bool DrawnAt(Road road, int k, double t, double x, double z)
		{
			if (road.Gaps.Count == 0)
			{
				return true;
			}
			double s = road.S[k] + (road.S[k + 1] - road.S[k]) * t;
			double sx = road.X[k + 1] - road.X[k], sz = road.Z[k + 1] - road.Z[k];
			double sl = Math.Sqrt(sx * sx + sz * sz);
			double across = sl > 0.0 ? ((z - road.Z[k]) * sx - (x - road.X[k]) * sz) / sl : 0.0;
			double f = Math.Max(0.0, Math.Min(1.0, 0.5 + 0.5 * across / Math.Max(1e-6, HalfAt(road, s))));
			foreach (Gap g in road.Gaps)
			{
				if (!g.Hub && s > g.R0 + (g.L0 - g.R0) * f && s < g.R1 + (g.L1 - g.R1) * f)
				{
					return false;
				}
			}
			return true;
		}

		/// <summary>Whether distance <paramref name="s"/> along the road is drawn (not in a cut), for things that lie beside it.</summary>
		internal static bool Shown(Road road, double s)
		{
			foreach (Gap g in road.Gaps)
			{
				if (s > g.C0 && s < g.C1)
				{
					return false;
				}
			}
			return true;
		}

		// ---- growth ------------------------------------------------------------------------------------------------

		/// <summary>
		/// Streets grown out from the roads of a town or village, the way Parish and Müller grow city streets: along each road in the place,
		/// side streets branch off every 60 to 120 m (more often near the centre), each a short random walk; each step obeys local rules: a
		/// street that would cross another stops there (a junction), one that comes near another joins it, one near an existing junction
		/// snaps to it, and one that leaves the place, reaches water or gets too steep stops. Streets then branch again, less often. The
		/// result is the denser-in-the-middle, T-junction-rich network real towns have, never a grid.
		/// </summary>
		private static void Grow(Rng rng, Places.Place place)
		{
			bool town = place.Kind == PlaceKind.Town;
			int depthMost = town ? 3 : 2;
			Queue<(int road, int depth)> queue = new Queue<(int, int)>();

			// The old roads out of the centre to the place's fields, spread round the compass between the roads already arriving.
			int radials = town ? 5 : 2;
			double turn = rng.Next() * 2.0 * DetMath.Pi;
			double start = WorldGen.Base(place.X, place.Z);
			bool hub = segments.Snap(place.X, place.Z, place.Radius * 0.25, -1, out double cx, out double cz, out double cy);
			for (int k = 0; k < radials; k++)
			{
				double angle = turn + k * 2.0 * DetMath.Pi / radials + rng.Range(-0.3, 0.3);
				Road radial = Walk(rng, hub ? cx : place.X, hub ? cz : place.Z, hub ? cy : start, angle, place.Radius * rng.Range(0.8, 1.05), place, RoadKind.Street, -1, 0.08);
				if (radial != null)
				{
					queue.Enqueue((Roads.Count - 1, 1));
				}
			}
			foreach (int r in segments.RoadsNear(place.X, place.Z, place.Radius))
			{
				if (Roads[r].Kind <= RoadKind.Lane)
				{
					queue.Enqueue((r, 0));
				}
			}
			int made = 0;
			while (queue.Count > 0 && made < (town ? 700 : 60))
			{
				(int r, int depth) = queue.Dequeue();
				Road parent = Roads[r];
				// Side streets 60 to 120 m apart in a town (200 to 400 units), so the blocks between them hold houses with gardens.
				double gap = rng.Range(0.7, 1.3) * (town ? 260.0 : 300.0);
				for (int i = 2; i < parent.Count - 2; i++)
				{
					if (parent.S[i] < gap)
					{
						continue;
					}
					double dx = parent.X[i] - place.X, dz = parent.Z[i] - place.Z;
					double from = Math.Sqrt(dx * dx + dz * dz) / place.Radius;
					if (from > 1.0)
					{
						continue;
					}
					gap = parent.S[i] + rng.Range(0.7, 1.3) * (town ? 260.0 : 300.0) * (1.0 + 0.6 * from);
					for (int side = -1; side <= 1; side += 2)
					{
						double chance = (town ? 0.92 : 0.7) * (1.0 - from * from) * (depth <= 1 ? 1.0 : 0.85 / depth);
						if (rng.Next() >= chance)
						{
							continue;
						}
						double length = rng.Range(250.0, town ? 900.0 : 500.0) * (1.0 - 0.4 * from);
						Road street = Branch(rng, parent, r, i, side, length, place, RoadKind.Street);
						if (street != null)
						{
							made++;
							if (depth + 1 <= depthMost)
							{
								queue.Enqueue((Roads.Count - 1, depth + 1));
							}
						}
					}
				}
			}
		}

		/// <summary>Farm tracks: dead ends off the lanes and minor roads in the country, into the fields.</summary>
		private static void Tracks(Rng rng)
		{
			int count = Roads.Count;
			for (int r = 0; r < count; r++)
			{
				Road parent = Roads[r];
				if (parent.Kind != RoadKind.Lane && parent.Kind != RoadKind.Secondary)
				{
					continue;
				}
				double next = rng.Range(300.0, 900.0);
				for (int i = 2; i < parent.Count - 2; i++)
				{
					if (parent.S[i] < next || parent.Bridge[i])
					{
						continue;
					}
					next = parent.S[i] + rng.Range(400.0, 1100.0);
					if (InPlace(parent.X[i], parent.Z[i]) || rng.Next() > 0.45)
					{
						continue;
					}
					Branch(rng, parent, r, i, rng.Next() < 0.5 ? -1 : 1, rng.Range(150.0, 450.0), null, RoadKind.Track);
				}
			}
		}

		/// <summary>
		/// Footpaths, the way real ones run: on from the dead end of a street in a town or village, out across the fields, until they
		/// meet a road (or a track) or have gone their length; they stop at water and on steep ground (<see cref="Walk"/>).
		/// </summary>
		private static void Footpaths(Rng rng)
		{
			int count = Roads.Count;
			for (int r = 0; r < count; r++)
			{
				Road street = Roads[r];
				if (street.Kind != RoadKind.Street || street.Count < 4)
				{
					continue;
				}
				for (int end = 0; end < 2; end++)
				{
					int i = end == 0 ? 0 : street.Count - 1, j = end == 0 ? 1 : street.Count - 2;
					double x = street.X[i], z = street.Z[i];
					// A dead end: no other road at this end.
					if (segments.Snap(x, z, street.Half + 12.0, r, out double _, out double _, out double _) || rng.Next() > 0.7)
					{
						continue;
					}
					double angle = Atan2(z - street.Z[j], x - street.X[j]);
					Walk(rng, x, z, street.Y[i], angle, rng.Range(250.0, 700.0), null, RoadKind.Path, r, 0.25);
				}
			}
		}

		/// <summary>
		/// Through ways. Country lanes, farm tracks and footpaths ended in nothing too often (the owner's report: dead ends are rare in
		/// real country): real ones mostly run on to another road (a lane through a hamlet and out the far side, a track round the
		/// fields to the next lane, a path from stile to stile), so the small roads make loops. From the dead ends outside the towns and
		/// villages (every lane's, most tracks' and paths') a way of the same class is walked on (<see cref="Walk"/>, steered) towards a
		/// point on another road ahead (within 70 degrees of the way the road was going: one beside or behind made a hook back round,
		/// which the owner found daft): on each road near, its best point, counting one off to the side as up to twice as far as one
		/// straight ahead; never one back by the road's own start, which would close only a sliver. Kept only if it reaches a road it
		/// may end on (a lane never on a track or path, a track never on a path; smaller ones in its way it passes over). The roads are
		/// tried best first, up to three; a lane then tries the router to the best of them, which may bridge a stream the walk stops at.
		/// A lane's new way must also be much shorter than the way round by road (<see cref="RoadGraph"/>), or it is not worth it.
		/// </summary>
		private static void Throughs(Rng rng)
		{
			int count = Roads.Count;
			for (int r = 0; r < count; r++)
			{
				Road road = Roads[r];
				if ((road.Kind != RoadKind.Lane && road.Kind != RoadKind.Track && road.Kind != RoadKind.Path) || road == RallyAccess || road == ClimbAccess || road.Count < 4)
				{
					continue;
				}
				bool lane = road.Kind == RoadKind.Lane;
				// How far ahead to look and how often to carry on: every lane, most paths, tracks least (some still end in a field).
				double reach = lane ? 2500.0 : road.Kind == RoadKind.Track ? 700.0 : 1000.0;
				double chance = road.Kind == RoadKind.Track ? 0.55 : lane ? 1.0 : 0.75;
				RoadKind smallest = road.Kind == RoadKind.Path ? RoadKind.Path : road.Kind == RoadKind.Track ? RoadKind.Track : RoadKind.Lane;
				for (int end = 0; end < 2; end++)
				{
					int i = end == 0 ? 0 : road.Count - 1, j = end == 0 ? Math.Min(3, road.Count - 1) : Math.Max(0, road.Count - 4);
					int o = end == 0 ? road.Count - 1 : 0;
					double x = road.X[i], z = road.Z[i];
					if (segments.Snap(x, z, road.Half + 2.0, r, out double _, out double _, out double _, smallest) || InTown(x, z) || rng.Next() > chance)
					{
						continue;
					}
					double ahead = Atan2(z - road.Z[j], x - road.X[j]);
					double ax = DetMath.Cos(ahead), az = DetMath.Sin(ahead);
					// Each road's best point ahead (for a lane, anywhere but back the way it came: its router fallback cannot hook round).
					double widest = lane ? ThroughAround : ThroughAhead;
					List<(double score, int q, double x, double z, double d)> targets = new List<(double, int, double, double, double)>();
					foreach (int q in segments.RoadsNear(x, z, reach))
					{
						Road other = Roads[q];
						if (q == r || other.Kind > smallest || other.Kind == RoadKind.Drive || other.Kind >= RoadKind.Rally)
						{
							continue;
						}
						double best = double.MaxValue, bx = 0.0, bz = 0.0, bd = 0.0;
						for (int k = 0; k < other.Count; k += 2)
						{
							double cx = other.X[k], cz = other.Z[k];
							double d = Math.Sqrt((cx - x) * (cx - x) + (cz - z) * (cz - z));
							if (d < 60.0 || d > reach)
							{
								continue;
							}
							double cos = ((cx - x) * ax + (cz - z) * az) / d;
							if (cos < widest || (!lane && d > 1800.0))
							{
								continue;
							}
							double score = d * (2.0 - cos);
							double back = Math.Sqrt((cx - road.X[o]) * (cx - road.X[o]) + (cz - road.Z[o]) * (cz - road.Z[o]));
							if (score >= best || back < 250.0 || InTown(cx, cz))
							{
								continue;
							}
							best = score;
							bx = cx;
							bz = cz;
							bd = d;
						}
						if (best < double.MaxValue)
						{
							targets.Add((best, q, bx, bz, bd));
						}
					}
					targets.Sort((p, q) => p.score != q.score ? p.score.CompareTo(q.score) : p.q.CompareTo(q.q));
					int from = lane ? Anchor(x, z) : -1;
					bool done = false;
					int tried = 0;
					foreach ((double _, int q, double tx, double tz, double dist) in targets)
					{
						if (tried == 3)
						{
							break;
						}
						if (((tx - x) * ax + (tz - z) * az) / dist < ThroughAhead || dist > 1800.0)
						{
							continue;
						}
						// A lane only where the way round by road is much longer than the way across.
						if (lane && from >= 0)
						{
							int at = Anchor(tx, tz);
							if (at >= 0 && links.Distance(from, at, dist * ThroughGain) < double.MaxValue)
							{
								continue;
							}
						}
						tried++;
						Road made = Walk(rng, x, z, road.Y[i], ahead, dist * 1.6 + 60.0, null, road.Kind, r, 0.12, tx, tz, smallest, lane ? ThroughShortest : 50.0);
						if (made != null)
						{
							made.Name = lane ? road.Name + " on" : made.Name;
							done = true;
							break;
						}
					}
					// The router, for a lane the walks could not take on (over a stream, round a hill), to the best road worth reaching.
					if (lane && !done)
					{
						foreach ((double _, int q, double tx, double tz, double dist) in targets)
						{
							int at = from >= 0 ? Anchor(tx, tz) : -1;
							if (at >= 0 && links.Distance(from, at, dist * ThroughGain) < double.MaxValue)
							{
								continue;
							}
							List<int> path = router.Find(RoadKind.Lane, x, z, tx, tz, -1, LinkShare, true);
							if (path != null && PathLength(path) < dist * 1.8 + 200.0)
							{
								Build(RoadKind.Lane, road.Name + " on", path, x, z, double.NaN, 0.0, 0.0, true);
							}
							break;
						}
					}
				}
			}
		}

		/// <summary>
		/// The shortest through way a lane is given. One from a farmyard that met the farm's links a few dozen units on (47 to 61 units)
		/// only closed a little triangle of grass beside them, its lanes laid along theirs.
		/// </summary>
		private const double ThroughShortest = 120.0;

		/// <summary>A through way's target is within 70 degrees of the way the road was going (the cosine).</summary>
		private const double ThroughAhead = 0.342;

		/// <summary>A lane's routed through way may go anywhere within 120 degrees of the way it was going.</summary>
		private const double ThroughAround = -0.5;

		/// <summary>A lane's through way is built only if the way round by road is more than this many times the straight line.</summary>
		private const double ThroughGain = 1.5;

		/// <summary>The paved roads as a graph, from the back roads' links on (<see cref="Links"/>), for the way round by road.</summary>
		private static RoadGraph links;

		/// <summary>The paved road sample nearest (x, z), within 60, in <see cref="links"/> (brought up to date first); or -1.</summary>
		private static int Anchor(double x, double z)
		{
			links.Catch();
			return links.Anchor(x, z, 60.0);
		}

		/// <summary>Whether (x, z) is inside a town or village (not a hamlet or farm).</summary>
		private static bool InTown(double x, double z)
		{
			foreach (Places.Place p in Places.All)
			{
				double dx = x - p.X, dz = z - p.Z;
				if (p.Kind != PlaceKind.Hamlet && dx * dx + dz * dz < p.Radius * p.Radius)
				{
					return true;
				}
			}
			return false;
		}

		private static bool InPlace(double x, double z)
		{
			foreach (Places.Place p in Places.All)
			{
				double dx = x - p.X, dz = z - p.Z;
				if (dx * dx + dz * dz < (p.Radius + 100.0) * (p.Radius + 100.0))
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>One branch off road <paramref name="r"/> at sample <paramref name="i"/>, to the given side, at a right angle (give or take 12 degrees).</summary>
		private static Road Branch(Rng rng, Road parent, int r, int i, int side, double length, Places.Place place, RoadKind kind)
		{
			double tx = parent.X[i + 1] - parent.X[i - 1], tz = parent.Z[i + 1] - parent.Z[i - 1];
			if (tx * tx + tz * tz <= 0.0)
			{
				return null;
			}
			double angle = Atan2(-tx * side, tz * side) + rng.Range(-0.2, 0.2);
			return Walk(rng, parent.X[i], parent.Z[i], parent.Y[i], angle, length, place, kind, r, 0.18);
		}

		/// <summary>
		/// A new road walked out from (x, z) (on a road at height <paramref name="y"/>, or a place's centre): 30-unit steps, turning by up
		/// to <paramref name="wander"/> radians each step, stopped by the local rules (see <see cref="Grow"/>): it ends on a road it would
		/// cross, joins a road it comes near (not <paramref name="from"/>, the one it left, for its first steps), and stops before leaving
		/// the place, reaching water, or getting too steep. Added to the network if it came to 50 units or more.
		/// Steered (<paramref name="tx"/>, <paramref name="tz"/> given): it turns towards that point each step, never ends on the road it
		/// left, keeps out of towns and villages, passes over roads smaller than <paramref name="smallest"/> (a lane is not stopped by a
		/// farm track in its way), never turns back on itself (it gives up past <see cref="WalkTurn"/>: it hooked round to a road beside
		/// its own end, which the owner found daft), and is kept only if it ends on a road of class <paramref name="smallest"/> or bigger.
		/// </summary>
		private static Road Walk(Rng rng, double x, double z, double y, double angle, double length, Places.Place place, RoadKind kind, int from, double wander, double tx = double.NaN, double tz = double.NaN, RoadKind smallest = RoadKind.Path, double shortest = 50.0)
		{
			bool steered = !double.IsNaN(tx);
			const double seg = 30.0;
			List<(double x, double z)> pts = new List<(double x, double z)> { (x, z) };
			double endPin = double.NaN;
			int endRoad = -1;
			double walked = 0.0;
			double h = WorldGen.Base(x, z);
			double start = angle;
			RoadKind stops = steered ? smallest : RoadKind.Climb;
			while (walked < length)
			{
				angle += rng.Range(-wander, wander);
				if (steered)
				{
					double turn = Atan2(tz - z, tx - x) - angle;
					turn -= 2.0 * DetMath.Pi * Math.Floor((turn + DetMath.Pi) / (2.0 * DetMath.Pi));
					angle += Math.Max(-0.35, Math.Min(0.35, turn));
					if (Math.Abs(angle - start) > WalkTurn)
					{
						return null;
					}
				}
				double nx = x + DetMath.Cos(angle) * seg, nz = z + DetMath.Sin(angle) * seg;
				if (steered && InTown(nx, nz))
				{
					break;
				}
				if (place != null)
				{
					double dx = nx - place.X, dz = nz - place.Z;
					if (dx * dx + dz * dz > place.Radius * place.Radius * 1.1)
					{
						break;
					}
				}
				if (!double.IsNaN(Rivers.SurfaceAt(nx, nz)) || Rivers.Distance(nx, nz, out double plain) < plain * 0.5 + 25.0 || Circuit.Fenced(nx, nz, 40.0) || Rally.Fenced(nx, nz, 60.0) || HillClimb.Fenced(nx, nz, HillClimb.Fence))
				{
					break;
				}
				double nh = WorldGen.Base(nx, nz);
				if (Math.Abs(nh - h) / seg > Classes[(int)kind].Grade * 1.3)
				{
					break;
				}
				bool first = pts.Count < 3;
				// Crossing a road: stop on it.
				if (segments.Intersect(x, z, nx, nz, first || steered ? from : -1, out double ix, out double iz, out double iy, stops))
				{
					if (!first || from >= 0)
					{
						pts.Add((ix, iz));
						endPin = iy;
						endRoad = segments.Hit;
						break;
					}
				}
				// A street, track, path or drive (none joins the trunk) stops short of running alongside it on its paving or verge, with room for a bank between (the trunk takes no streets, and its outer
				// shoulder is wide: a village street once ran on to its edge and took its height in steps).
				if ((kind == RoadKind.Street || Unpaved(kind)) && segments.Snap(nx, nz, TrunkLanes.Half + Classes[(int)kind].Half + Verge * 2.0 + 12.0, -1, out double _, out double _, out double _, RoadKind.Trunk))
				{
					break;
				}
				// Near a road (not the one it left, at first): join it.
				if (!first && segments.Snap(nx, nz, 40.0, steered ? from : -1, out double sx, out double sz, out double sy, stops))
				{
					pts.Add((sx, sz));
					endPin = sy;
					endRoad = segments.Hit;
					break;
				}
				pts.Add((nx, nz));
				x = nx;
				z = nz;
				h = nh;
				walked += seg;
			}
			if (pts.Count < 3 && double.IsNaN(endPin))
			{
				return null;
			}
			if (steered && (double.IsNaN(endPin) || Roads[endRoad].Kind > smallest))
			{
				return null;
			}
			// A village's old road leaving from the middle of a road (not where roads end) leaves it square too.
			if (from < 0 && !steered && pts.Count >= 3 && segments.Snap(pts[0].x, pts[0].z, 0.5, -1, out double _, out double _, out double _))
			{
				int on = segments.Hit;
				Road o = Roads[on];
				double e0 = Math.Abs(o.X[0] - pts[0].x) + Math.Abs(o.Z[0] - pts[0].z), e1 = Math.Abs(o.X[o.Count - 1] - pts[0].x) + Math.Abs(o.Z[o.Count - 1] - pts[0].z);
				if (e0 > 3.0 && e1 > 3.0)
				{
					End begin = new End { Road = on, X = pts[0].x, Z = pts[0].z, Y = y };
					pts.Reverse();
					SquareEnd(pts, ref begin);
					pts.Reverse();
					y = begin.Road >= 0 ? begin.Y : WorldGen.Base(pts[0].x, pts[0].z);
				}
			}
			// Meeting a road at a slant, it bends round to meet it square (or stops short of it, a dead end).
			if (endRoad >= 0)
			{
				End end = new End { Road = endRoad, X = pts[pts.Count - 1].x, Z = pts[pts.Count - 1].z, Y = endPin };
				SquareEnd(pts, ref end);
				if (end.Road < 0 && steered)
				{
					return null;
				}
				endPin = end.Road < 0 ? double.NaN : end.Y;
			}
			if (pts.Count < 3 && double.IsNaN(endPin))
			{
				return null;
			}
			Road road = Make(kind, kind == RoadKind.Track ? "Track" : kind == RoadKind.Drive ? "Drive" : kind == RoadKind.Path ? "Footpath" : (place != null ? place.Name + " street" : "Street"), Lines.Resample(Rounded(pts), Step));
			if (road.S[road.Count - 1] < shortest)
			{
				return null;
			}
			// A steered way pinned at both ends to roads' heights must be able to climb between them at its grade (a short one between a
			// track in a hollow and a road on a bank was not).
			if (steered && Math.Abs(endPin - y) > Classes[(int)kind].Grade * 0.8 * road.S[road.Count - 1])
			{
				return null;
			}
			List<(int idx, double y)> pins = new List<(int, double)> { (0, y) };
			pins.Add((road.Count - 1, double.IsNaN(endPin) ? WorldGen.Base(road.X[road.Count - 1], road.Z[road.Count - 1]) : endPin));
			Add(road, pins);
			return road;
		}

		/// <summary>The most a steered walk may turn from the way it set out, in all: 110 degrees.</summary>
		private const double WalkTurn = 1.92;

		/// <summary>One round of corner cutting, ends kept: softens a walk's 30-unit steps.</summary>
		private static List<(double x, double z)> Rounded(List<(double x, double z)> pts)
		{
			List<(double x, double z)> next = new List<(double x, double z)> { pts[0] };
			for (int i = 0; i + 1 < pts.Count; i++)
			{
				(double x0, double z0) = pts[i];
				(double x1, double z1) = pts[i + 1];
				if (i > 0)
				{
					next.Add((x0 * 0.75 + x1 * 0.25, z0 * 0.75 + z1 * 0.25));
				}
				if (i + 2 < pts.Count)
				{
					next.Add((x0 * 0.25 + x1 * 0.75, z0 * 0.25 + z1 * 0.75));
				}
			}
			next.Add(pts[pts.Count - 1]);
			return next;
		}

		/// <summary>atan2 from plain arithmetic (a polynomial good to about 1e-5 radians), the same on every machine.</summary>
		internal static double Atan2(double y, double x)
		{
			double ax = Math.Abs(x), ay = Math.Abs(y);
			if (ax == 0.0 && ay == 0.0)
			{
				return 0.0;
			}
			double a = Math.Min(ax, ay) / Math.Max(ax, ay);
			double s = a * a;
			double r = ((-0.0464964749 * s + 0.15931422) * s - 0.327622764) * s * a + a;
			if (ay > ax)
			{
				r = DetMath.Pi / 2.0 - r;
			}
			if (x < 0.0)
			{
				r = DetMath.Pi - r;
			}
			return y < 0.0 ? -r : r;
		}

		/// <summary>
		/// The spawn on the town's road in (which runs from the town's middle out to the trunk road): the sample about the town's radius
		/// out, clear of bridges, in the right-hand lane facing the middle; the stretch round it is levelled for the grid.
		/// </summary>
		private static void SpawnOnLink(Road link, Places.Place town)
		{
			int best = -1;
			double bestOff = double.MaxValue;
			for (int k = 14; k < link.Count - 24; k++)
			{
				bool clear = true;
				for (int j = k - 14; j <= k + 22 && clear; j++)
				{
					clear = !link.Bridge[j];
				}
				double dx = link.X[k] - town.X, dz = link.Z[k] - town.Z;
				double off = Math.Abs(Math.Sqrt(dx * dx + dz * dz) - town.Radius * 1.05);
				if (clear && off < bestOff)
				{
					bestOff = off;
					best = k;
				}
			}
			if (best < 0)
			{
				return;
			}
			int i = best;
			// Towards the middle is towards the road's start.
			double dirX = link.X[i - 1] - link.X[i + 1], dirZ = link.Z[i - 1] - link.Z[i + 1];
			double d = Math.Sqrt(dirX * dirX + dirZ * dirZ);
			SpawnDirX = dirX / d;
			SpawnDirZ = dirZ / d;
			// Level from 12 samples ahead (towards the town) to 20 behind: the grid, the spawn and the start lights.
			int a = Math.Max(0, i - 12), b = Math.Min(link.Count - 1, i + 20);
			double level = link.Y[i];
			for (int k = a; k <= b; k++)
			{
				link.Y[k] = level;
			}
			Hold(link, Classes[(int)RoadKind.Primary].Grade, 0, link.Count - 1);
			// The right-hand lane's centre is 7 right of the middle; the other car of each pair goes in the other lane, 14 to the left.
			SpawnX = link.X[i] + SpawnDirZ * 7.0;
			SpawnZ = link.Z[i] - SpawnDirX * 7.0;
			SpawnY = level;
			SpawnPair = -14.0;
		}

		/// <summary>
		/// The spawn on the trunk road where it passes closest to the main town, in the inner eastbound lane: only a fallback, as the
		/// spawn moves onto the main town's road in (<see cref="SpawnOnLink"/>) once that is built, so the trunk is levelled for it
		/// (<see cref="LevelGrid"/>) only if it stays here; levelled always, it left a dead-level stretch nobody used, with plain corners
		/// at its ends.
		/// </summary>
		private static void Spawn(Road trunk, Places.Place town)
		{
			int i = trunk.Count / 2;
			if (town != null)
			{
				double best = double.MaxValue;
				for (int k = 60; k < trunk.Count - 60; k++)
				{
					double dx = trunk.X[k] - town.X, dz = trunk.Z[k] - town.Z;
					if (dx * dx + dz * dz < best && !trunk.Bridge[k])
					{
						best = dx * dx + dz * dz;
						i = k;
					}
				}
				// A little before the closest point, so the junction to the town is just ahead.
				i = Math.Max(30, i - 40);
			}
			double dirX = trunk.X[i + 1] - trunk.X[i - 1], dirZ = trunk.Z[i + 1] - trunk.Z[i - 1];
			double d = Math.Sqrt(dirX * dirX + dirZ * dirZ);
			SpawnDirX = dirX / d;
			SpawnDirZ = dirZ / d;
			trunkSpawn = i;
			// Right of the direction of travel: (dz, -dx), in the middle of the inner lane.
			const double lane = TrunkLanes.InnerMid;
			SpawnX = trunk.X[i] + SpawnDirZ * lane;
			SpawnZ = trunk.Z[i] - SpawnDirX * lane;
			SpawnY = trunk.Y[i];
		}

		/// <summary>The trunk's sample the fallback spawn is at (<see cref="Spawn"/>).</summary>
		private static int trunkSpawn;

		/// <summary>
		/// Levels the trunk for the fallback spawn: dead level from 20 samples behind it to 12 ahead, the grid, the spawn and the start
		/// lights. The Multiplayer mod puts every car at one fixed height on the grid, which must not be under the road anywhere along it.
		/// </summary>
		private static void LevelGrid(Road trunk)
		{
			int i = trunkSpawn;
			int a = Math.Max(0, i - 20), b = Math.Min(trunk.Count - 1, i + 12);
			double level = trunk.Y[i];
			for (int k = a; k <= b; k++)
			{
				trunk.Y[k] = level;
				trunk.Bridge[k] = false;
				trunk.Over[k] = false;
			}
			Hold(trunk, Classes[0].Grade, 0, trunk.Count - 1);
			SpawnY = level;
		}

		// ---- the ground --------------------------------------------------------------------------------------------

		private const double Cell = 128.0;
		private const int Cells = 260;
		private const double Origin0 = -Cells * Cell / 2.0;
		private static int[] cellStart;
		private static long[] cellItems;

		/// <summary>The widest bank (cut or fill) any road has, plus its shoulder: how far a road's bed can reach.</summary>
		private static double Reach(Road road)
		{
			return road.Half + Shoulder + Classes[(int)road.Kind].Bank;
		}

		/// <summary>Each road segment is listed in every 128-unit cell its bank can reach, so <see cref="Ground"/> only looks at the few near a point.</summary>
		private static void Index()
		{
			int[] counts = new int[Cells * Cells + 1];
			for (int pass = 0; pass < 2; pass++)
			{
				if (pass == 1)
				{
					cellStart = new int[Cells * Cells + 1];
					for (int c = 0; c < Cells * Cells; c++)
					{
						cellStart[c + 1] = cellStart[c] + counts[c];
					}
					cellItems = new long[cellStart[Cells * Cells]];
					Array.Clear(counts, 0, counts.Length);
				}
				for (int r = 0; r < Roads.Count; r++)
				{
					Road road = Roads[r];
					double reach = Reach(road);
					for (int i = 0; i + 1 < road.Count; i++)
					{
						// Stretches cut out at a junction leave the ground alone: the other road's bed is the ground there. Bridges are listed
						// (they may cut a bank, never fill: see Ground) but other lookups pass over them (Deck).
						if (Hidden(road, i))
						{
							continue;
						}
						int c0 = CellOf(Math.Min(road.X[i], road.X[i + 1]) - reach);
						int c1 = CellOf(Math.Max(road.X[i], road.X[i + 1]) + reach);
						int r0 = CellOf(Math.Min(road.Z[i], road.Z[i + 1]) - reach);
						int r1 = CellOf(Math.Max(road.Z[i], road.Z[i + 1]) + reach);
						for (int cz = r0; cz <= r1; cz++)
						{
							for (int cx = c0; cx <= c1; cx++)
							{
								int c = cz * Cells + cx;
								if (pass == 1)
								{
									cellItems[cellStart[c] + counts[c]] = ((long)r << 32) | (uint)i;
								}
								counts[c]++;
							}
						}
					}
				}
			}
		}

		private static int CellOf(double v)
		{
			return Math.Max(0, Math.Min(Cells - 1, (int)Math.Floor((v - Origin0) / Cell)));
		}

		/// <summary>Whether piece i of the road is on a bridge's deck (both ends): it only ever cuts the ground, and lookups other than <see cref="Ground"/> pass over it.</summary>
		private static bool Deck(Road road, int i)
		{
			return road.Bridge[i] && road.Bridge[i + 1];
		}

		/// <summary>Whether piece i of the road is wholly in a cut (not drawn at all).</summary>
		private static bool Hidden(Road road, int i)
		{
			foreach (Gap g in road.Gaps)
			{
				if (!g.Hub && road.S[i] >= Math.Min(g.L0, g.R0) && road.S[i + 1] <= Math.Max(g.L1, g.R1))
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// The ground at (x, z) given the land there (<paramref name="land"/>), from sea level: the bed of the nearest road where a road
		/// is, and a bank blending back to the land beside it, wider where the road is far above or below the land (up to the class's
		/// limit), so cuts and embankments are about 1 in 1.6. Where two roads' banks overlap, the one that claims the point most wins.
		/// A farm track or footpath presses a shallow bed into the ground, flat a little past its ribbon, with soft edges; where such
		/// beds overlap the lowest is taken. A bridge never fills the ground, so the river runs under it, but it cuts a bank that stands
		/// above its deck (a road in a cutting crossing a river in a gorge: the bank tops stood 3 over the deck's ends at
		/// (208, -2517)); the banks by a bridge never fill the river's channel under it.
		/// </summary>
		internal static double Ground(double x, double z, double land)
		{
			if (cellStart == null)
			{
				return land;
			}
			int c = CellOf(z) * Cells + CellOf(x);
			double bestW = 0.0;
			double bestD = double.MaxValue;
			double bestY = land;
			bool bestAbut = false;
			bool bestUnpaved = false;
			double paved = double.MaxValue;
			double unpaved = double.MaxValue;
			int road1 = -1;
			double near1 = double.MaxValue, y1 = 0.0;
			// A cell lists each road's segments together, so the nearest segment of each road is tracked as they go by.
			int road0 = -1;
			double near0 = double.MaxValue, y0 = 0.0, half0 = 0.0;
			for (int k = cellStart[c]; k < cellStart[c + 1]; k++)
			{
				long item = cellItems[k];
				int r = (int)(item >> 32);
				Road road = Roads[r];
				int i = (int)(uint)item;
				bool track = Unpaved(road.Kind);
				Lines.Project(road.X, road.Z, i, x, z, out double t, out double d);
				// Of a piece a cut runs into, only the drawn part makes a bed.
				if (t < road.From[i] || t > road.To[i])
				{
					t = Math.Max(road.From[i], Math.Min(road.To[i], t));
					double px = road.X[i] + (road.X[i + 1] - road.X[i]) * t - x, pz = road.Z[i] + (road.Z[i + 1] - road.Z[i]) * t - z;
					d = Math.Sqrt(px * px + pz * pz);
				}
				double ry = road.Y[i] + (road.Y[i + 1] - road.Y[i]) * t - (track ? TrackDepth : BedDepth);
				// A mouth's cross-fall carries on into its bed and shoulders.
				double tilt = road.Tilt == null ? 0.0 : road.Tilt[i] + (road.Tilt[i + 1] - road.Tilt[i]) * t;
				if (tilt != 0.0)
				{
					double sx = road.X[i + 1] - road.X[i], sz = road.Z[i + 1] - road.Z[i];
					double sl = Math.Sqrt(sx * sx + sz * sz);
					double across = sl > 0.0 ? ((z - road.Z[i]) * sx - (x - road.X[i]) * sz) / sl : 0.0;
					double most0 = road.Half + Shoulder;
					ry += tilt * Math.Max(-most0, Math.Min(most0, across));
				}
				if (r != road0)
				{
					if (near0 < half0 + 1.5)
					{
						paved = Math.Min(paved, y0);
					}
					road0 = r;
					near0 = double.MaxValue;
				}
				// A track has no paving to keep the ground under.
				if (d < near0 && !track)
				{
					near0 = d;
					y0 = ry;
					half0 = road.Half;
				}
				// A deck over lower ground (the water, the river's banks below it) leaves that ground alone; the paving cap above still
				// lowers any bank under it that stands higher.
				if (Deck(road, i) && ry >= land)
				{
					continue;
				}
				double inner = road.Half + (track ? EdgeOf(road.Kind) + UnpavedFlat : Shoulder);
				// Where tracks and paths meet, their flat beds overlap: the ground takes the lowest (each road's by its nearest segment),
				// so every ribbon is over it.
				if (track && d < inner)
				{
					if (r != road1)
					{
						if (road1 >= 0)
						{
							unpaved = Math.Min(unpaved, y1);
						}
						road1 = r;
						near1 = double.MaxValue;
					}
					if (d < near1)
					{
						near1 = d;
						y1 = ry;
					}
				}
				double most = Classes[(int)road.Kind].Bank;
				if (d >= inner + most)
				{
					continue;
				}
				double bank = track ? Math.Max(4.0, Math.Min(most, Math.Abs(land - ry) * 1.6 + 2.0)) : Math.Max(12.0, Math.Min(most, Math.Abs(land - ry) * 1.6 + 8.0));
				double w = 1.0 - Noise.Step(inner, inner + bank, d);
				// Near a road several of its segments claim a point fully; the nearest one has the right height (the others' ends are a
				// little further along the road, and so a little higher or lower on a grade).
				if (w > bestW + 1e-9 || (w > bestW - 1e-9 && d < bestD))
				{
					bestW = w;
					bestD = d;
					bestY = ry;
					bestAbut = road.Abut != null && (road.Abut[i] || road.Abut[i + 1]);
					bestUnpaved = track;
				}
			}
			// Under any road's paving (each road by its nearest segment) the ground stays below it, whichever road claims the point.
			if (near0 < half0 + 1.5)
			{
				paved = Math.Min(paved, y0);
			}
			if (road1 >= 0)
			{
				unpaved = Math.Min(unpaved, y1);
			}
			// One road's own bed is the ground already; only where two or more overlap does the lowest matter.
			double ground = Math.Min(land + (bestY - land) * bestW, paved);
			if (unpaved < ground && bestUnpaved && bestW >= 1.0 - 1e-9)
			{
				ground = unpaved;
			}
			// Under a hub's plate (its corners lie outside the arms' paving) the ground stays below it.
			if (Hubs.Count > 0 && OnHub(x, z, out double plate))
			{
				ground = Math.Min(ground, plate - BedDepth);
			}
			// The embankment up to a bridge stops at the water: the river keeps its channel under the deck.
			if (bestAbut && ground > land && Rivers.Channel(x, z, 2.0, out double _))
			{
				return land;
			}
			return ground;
		}

		/// <summary>
		/// Distance from (x, z) to the nearest road of class <paramref name="kind"/> or smaller (and <paramref name="smallest"/> or
		/// bigger), up to <paramref name="most"/>.
		/// </summary>
		internal static double Nearest(double x, double z, double most, RoadKind kind, RoadKind smallest = RoadKind.Path)
		{
			if (cellStart == null)
			{
				return most;
			}
			int c = CellOf(z) * Cells + CellOf(x);
			double best = most;
			for (int k = cellStart[c]; k < cellStart[c + 1]; k++)
			{
				long item = cellItems[k];
				Road road = Roads[(int)(item >> 32)];
				if (road.Kind < kind || road.Kind > smallest)
				{
					continue;
				}
				int i = (int)(uint)item;
				if (Deck(road, i) || Math.Abs(road.X[i] - x) > best + 10.0 || Math.Abs(road.Z[i] - z) > best + 10.0)
				{
					continue;
				}
				Lines.Project(road.X, road.Z, i, x, z, out double _, out double d);
				best = Math.Min(best, d);
			}
			return best;
		}

		/// <summary>
		/// For each of a tile's <paramref name="pixels"/> x <paramref name="pixels"/> pixels, how far its centre is from the nearest road's
		/// edge, counting a paved road's verge and a track's or path's soft edges as the road (up to 20; negative on a road), from the
		/// road pieces of the tile and its neighbours. For keeping trees and grass off the roads without asking every pixel.
		/// </summary>
		internal static float[] Clearance(int tx, int tz, float tileSize, int pixels)
		{
			float[] clear = new float[pixels * pixels];
			for (int k = 0; k < clear.Length; k++)
			{
				clear[k] = 20f;
			}
			double ox = tx * (double)tileSize, oz = tz * (double)tileSize;
			double size = tileSize / (double)pixels;
			for (int j = tz - 1; j <= tz + 1; j++)
			{
				for (int i = tx - 1; i <= tx + 1; i++)
				{
					List<long> list = PiecesIn(i, j, tileSize);
					if (list == null)
					{
						continue;
					}
					foreach (long piece in list)
					{
						Road road = Roads[(int)(piece >> 32)];
						int k = (int)(uint)piece;
						double width = road.Half + (Unpaved(road.Kind) ? EdgeOf(road.Kind) : Verge);
						double reach = width + 20.0;
						int p0 = Math.Max(0, (int)Math.Floor((Math.Min(road.X[k], road.X[k + 1]) - reach - ox) / size));
						int p1 = Math.Min(pixels - 1, (int)Math.Floor((Math.Max(road.X[k], road.X[k + 1]) + reach - ox) / size));
						int q0 = Math.Max(0, (int)Math.Floor((Math.Min(road.Z[k], road.Z[k + 1]) - reach - oz) / size));
						int q1 = Math.Min(pixels - 1, (int)Math.Floor((Math.Max(road.Z[k], road.Z[k + 1]) + reach - oz) / size));
						for (int q = q0; q <= q1; q++)
						{
							for (int p = p0; p <= p1; p++)
							{
								Lines.Project(road.X, road.Z, k, ox + (p + 0.5) * size, oz + (q + 0.5) * size, out double _, out double d);
								float edge = (float)(d - width);
								if (edge < clear[q * pixels + p])
								{
									clear[q * pixels + p] = edge;
								}
							}
						}
					}
				}
			}
			return clear;
		}

		/// <summary>
		/// Whether (x, z) is on the drawn paving of a road other than <paramref name="self"/> (a little past its edge counts): verges are
		/// left out there, so a verge never lies on a road it meets.
		/// </summary>
		internal static bool OnOtherPaving(double x, double z, int self)
		{
			if (cellStart == null)
			{
				return false;
			}
			if (OnHub(x, z, out double _))
			{
				return true;
			}
			int c = CellOf(z) * Cells + CellOf(x);
			for (int k = cellStart[c]; k < cellStart[c + 1]; k++)
			{
				long item = cellItems[k];
				int r = (int)(item >> 32);
				Road road = Roads[r];
				if (r == self || Unpaved(road.Kind))
				{
					continue;
				}
				int i = (int)(uint)item;
				if (Deck(road, i) || Math.Abs(road.X[i] - x) > road.Half + Flare + 12.0 || Math.Abs(road.Z[i] - z) > road.Half + Flare + 12.0)
				{
					continue;
				}
				Lines.Project(road.X, road.Z, i, x, z, out double t, out double d);
				double s = road.S[i] + (road.S[i + 1] - road.S[i]) * t;
				if (d < HalfAt(road, s) + 0.5 && Shown(road, s))
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Whether (x, z) may be built on for road <paramref name="own"/> (-1: for no road): at least <paramref name="margin"/> off every
		/// road's edge, and no other road's edge nearer than <paramref name="ownEdge"/> (its distance from its own road's edge), so each
		/// road builds only on its own side of a block; road <paramref name="also"/> (-1: none) may be nearer.
		/// </summary>
		internal static bool Claims(double x, double z, int own, double ownEdge, double margin, int also = -1)
		{
			if (cellStart == null)
			{
				return true;
			}
			int c = CellOf(z) * Cells + CellOf(x);
			for (int k = cellStart[c]; k < cellStart[c + 1]; k++)
			{
				long item = cellItems[k];
				int r = (int)(item >> 32);
				Road road = Roads[r];
				int i = (int)(uint)item;
				if (Deck(road, i))
				{
					continue;
				}
				Lines.Project(road.X, road.Z, i, x, z, out double _, out double d);
				double edge = d - road.Half;
				if (edge < margin || (own >= 0 && r != own && r != also && edge < ownEdge - 0.5))
				{
					return false;
				}
			}
			return true;
		}

		/// <summary>Whether (x, z) is at least <paramref name="margin"/> from the edge of every road but <paramref name="own"/>, and from its own a verge's width less a hair (the lot's front is a verge's width from it; bridges' decks aside).</summary>
		internal static bool Clear(double x, double z, int own, double margin)
		{
			if (cellStart == null)
			{
				return true;
			}
			int c = CellOf(z) * Cells + CellOf(x);
			for (int k = cellStart[c]; k < cellStart[c + 1]; k++)
			{
				long item = cellItems[k];
				int r = (int)(item >> 32);
				Road road = Roads[r];
				int i = (int)(uint)item;
				if (Deck(road, i))
				{
					continue;
				}
				Lines.Project(road.X, road.Z, i, x, z, out double _, out double d);
				if (d - road.Half < (r == own ? Verge - 0.5 : margin))
				{
					return false;
				}
			}
			return true;
		}

		/// <summary>Whether a road other than <paramref name="own"/> (paved or not; bridges' decks aside) has its edge within <paramref name="margin"/> of (x, z): the highway's guard rail stops short of it.</summary>
		internal static bool NearOther(double x, double z, int own, double margin)
		{
			if (cellStart == null)
			{
				return false;
			}
			int c = CellOf(z) * Cells + CellOf(x);
			for (int k = cellStart[c]; k < cellStart[c + 1]; k++)
			{
				long item = cellItems[k];
				int r = (int)(item >> 32);
				Road road = Roads[r];
				int i = (int)(uint)item;
				if (r == own || Deck(road, i))
				{
					continue;
				}
				Lines.Project(road.X, road.Z, i, x, z, out double _, out double d);
				if (d - road.Half < margin)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// The nearest point on a road (not on a bridge) to (x, z), looked for in the tiles round it, and the road's direction there. For
		/// putting a car back on dry land.
		/// </summary>
		internal static bool NearestRoad(double x, double z, float tileSize, out double rx, out double rz, out double dx, out double dz)
		{
			return NearestRoad(x, z, tileSize, out rx, out rz, out dx, out dz, out Road _);
		}

		/// <summary>As above, with the road found (for its kind and width: a reset puts the car in a lane, not on the trunk road's median).</summary>
		internal static bool NearestRoad(double x, double z, float tileSize, out double rx, out double rz, out double dx, out double dz, out Road found)
		{
			rx = rz = dx = dz = 0.0;
			found = null;
			int tx = (int)Math.Floor(x / tileSize), tz = (int)Math.Floor(z / tileSize);
			for (int reach = 1; reach <= 8; reach *= 2)
			{
				double best = double.MaxValue;
				for (int j = tz - reach; j <= tz + reach; j++)
				{
					for (int i = tx - reach; i <= tx + reach; i++)
					{
						List<long> list = PiecesIn(i, j, tileSize);
						if (list == null)
						{
							continue;
						}
						foreach (long piece in list)
						{
							Road road = Roads[(int)(piece >> 32)];
							int k = (int)(uint)piece;
							if (road.Bridge[k] || Unpaved(road.Kind))
							{
								continue;
							}
							Lines.Project(road.X, road.Z, k, x, z, out double t, out double d);
							if (d < best)
							{
								best = d;
								rx = road.X[k] + (road.X[k + 1] - road.X[k]) * t;
								rz = road.Z[k] + (road.Z[k + 1] - road.Z[k]) * t;
								double len = Math.Max(1e-9, road.S[k + 1] - road.S[k]);
								dx = (road.X[k + 1] - road.X[k]) / len;
								dz = (road.Z[k + 1] - road.Z[k]) / len;
								found = road;
							}
						}
					}
				}
				if (best < double.MaxValue)
				{
					return true;
				}
			}
			return false;
		}

		// ---- tiles -------------------------------------------------------------------------------------------------

		private static Dictionary<long, List<long>> pieces;
		private static readonly object piecesGate = new object();

		/// <summary>
		/// The road pieces (road, sample i to i + 1) whose middle is in tile (tx, tz) of side <paramref name="tileSize"/>. Each piece is
		/// drawn by exactly one tile, and neighbouring pieces share their end points, so the road is seamless across tile edges.
		/// </summary>
		internal static List<long> PiecesIn(int tx, int tz, float tileSize)
		{
			Ensure();
			lock (piecesGate)
			{
				if (pieces == null)
				{
					pieces = new Dictionary<long, List<long>>();
					for (int r = 0; r < Roads.Count; r++)
					{
						Road road = Roads[r];
						for (int i = 0; i + 1 < road.Count; i++)
						{
							int px = (int)Math.Floor((road.X[i] + road.X[i + 1]) * 0.5 / tileSize);
							int pz = (int)Math.Floor((road.Z[i] + road.Z[i + 1]) * 0.5 / tileSize);
							long key = ((long)px << 32) | (uint)pz;
							if (!pieces.TryGetValue(key, out List<long> list))
							{
								list = new List<long>();
								pieces[key] = list;
							}
							list.Add(((long)r << 32) | (uint)i);
						}
					}
				}
				return pieces.TryGetValue(((long)tx << 32) | (uint)tz, out List<long> found) ? found : null;
			}
		}

		// ---- the segments, while building --------------------------------------------------------------------------

		/// <summary>
		/// The segments of every road built so far, by 64-unit cell (a segment is listed under both its ends' cells; segments are 8
		/// long), for snapping a new road onto the network and finding where it crosses.
		/// </summary>
		private sealed class Segments
		{
			private const double Size = 64.0;
			private readonly Dictionary<long, List<long>> grid = new Dictionary<long, List<long>>();

			/// <summary>The road the last <see cref="Snap"/> or <see cref="Intersect"/> that found one found (for checking its class).</summary>
			internal int Hit = -1;

			private static long Key(int i, int j)
			{
				return ((long)i << 32) | (uint)j;
			}

			private static int Cell(double v)
			{
				return (int)Math.Floor(v / Size);
			}

			internal void Add(int r, Road road)
			{
				for (int i = 0; i + 1 < road.Count; i++)
				{
					long k0 = Key(Cell(road.X[i]), Cell(road.Z[i]));
					long k1 = Key(Cell(road.X[i + 1]), Cell(road.Z[i + 1]));
					Put(k0, ((long)r << 32) | (uint)i);
					if (k1 != k0)
					{
						Put(k1, ((long)r << 32) | (uint)i);
					}
				}
			}

			/// <summary>Road r was replaced by a longer copy (an extension at an edge): its entries are rebuilt.</summary>
			internal void Replace(int r, Road old, Road longer)
			{
				foreach (List<long> list in grid.Values)
				{
					list.RemoveAll(item => (int)(item >> 32) == r);
				}
				Add(r, longer);
			}

			private void Put(long key, long item)
			{
				if (!grid.TryGetValue(key, out List<long> list))
				{
					list = new List<long>();
					grid[key] = list;
				}
				list.Add(item);
			}

			/// <summary>Every road with a segment within <paramref name="radius"/> of (x, z) (by cells), each once, lowest index first.</summary>
			internal List<int> RoadsNear(double x, double z, double radius)
			{
				SortedSet<int> found = new SortedSet<int>();
				for (int j = Cell(z - radius); j <= Cell(z + radius); j++)
				{
					for (int i = Cell(x - radius); i <= Cell(x + radius); i++)
					{
						if (grid.TryGetValue(Key(i, j), out List<long> list))
						{
							foreach (long item in list)
							{
								found.Add((int)(item >> 32));
							}
						}
					}
				}
				return new List<int>(found);
			}

			/// <summary>
			/// The nearest point within <paramref name="radius"/> on any road (except road <paramref name="skip"/>, and roads smaller than
			/// <paramref name="smallest"/>), with the road's height there.
			/// </summary>
			internal bool Snap(double x, double z, double radius, int skip, out double px, out double pz, out double py, RoadKind smallest = RoadKind.Climb)
			{
				px = pz = py = 0.0;
				double best = radius;
				bool found = false;
				for (int j = Cell(z - radius); j <= Cell(z + radius); j++)
				{
					for (int i = Cell(x - radius); i <= Cell(x + radius); i++)
					{
						if (!grid.TryGetValue(Key(i, j), out List<long> list))
						{
							continue;
						}
						foreach (long item in list)
						{
							int r = (int)(item >> 32);
							if (r == skip || Roads[r].Kind > smallest)
							{
								continue;
							}
							Road road = Roads[r];
							int k = (int)(uint)item;
							Lines.Project(road.X, road.Z, k, x, z, out double t, out double d);
							if (d < best)
							{
								best = d;
								px = road.X[k] + (road.X[k + 1] - road.X[k]) * t;
								pz = road.Z[k] + (road.Z[k + 1] - road.Z[k]) * t;
								py = road.Y[k] + (road.Y[k + 1] - road.Y[k]) * t;
								found = true;
								Hit = r;
							}
						}
					}
				}
				return found;
			}

			/// <summary>
			/// If (x, z) is on the paving of a road already built (within its half width plus <paramref name="margin"/>), that road's
			/// height there: the biggest such road (it is the one drawn on top), then the one the point is furthest inside.
			/// </summary>
			internal bool Under(double x, double z, double margin, out double y)
			{
				y = 0.0;
				double best = double.MaxValue;
				int bestKind = int.MaxValue;
				bool found = false;
				for (int j = Cell(z - 40.0); j <= Cell(z + 40.0); j++)
				{
					for (int i = Cell(x - 40.0); i <= Cell(x + 40.0); i++)
					{
						if (!grid.TryGetValue(Key(i, j), out List<long> list))
						{
							continue;
						}
						foreach (long item in list)
						{
							Road road = Roads[(int)(item >> 32)];
							int k = (int)(uint)item;
							Lines.Project(road.X, road.Z, k, x, z, out double t, out double d);
							double inside = d - Widened(road, k, t) - margin;
							if (inside < 0.0 && ((int)road.Kind < bestKind || ((int)road.Kind == bestKind && inside < best)))
							{
								best = inside;
								bestKind = (int)road.Kind;
								y = road.Y[k] + (road.Y[k + 1] - road.Y[k]) * t;
								found = true;
							}
						}
					}
				}
				return found;
			}

			/// <summary>
			/// The road (not <paramref name="skip"/>) whose paving (x, z) is on, within its half width less <paramref name="inset"/> and
			/// past neither of its ends (its ribbon ends square, with no round cap): of class <paramref name="kind"/> or bigger, and if of
			/// that class then built before road <paramref name="before"/>; the biggest, then the one it is furthest inside. -1 for none.
			/// </summary>
			internal int Paving(double x, double z, int skip, RoadKind kind, int before, double inset, out double y)
			{
				y = 0.0;
				int found = -1;
				double best = double.MaxValue;
				int bestKind = int.MaxValue;
				double reach = 40.0 - Math.Min(0.0, inset);
				for (int j = Cell(z - reach); j <= Cell(z + reach); j++)
				{
					for (int i = Cell(x - reach); i <= Cell(x + reach); i++)
					{
						if (!grid.TryGetValue(Key(i, j), out List<long> list))
						{
							continue;
						}
						foreach (long item in list)
						{
							int r = (int)(item >> 32);
							Road road = Roads[r];
							bool over = road.Kind < kind || (road.Kind == kind && r < before);
							if (r == skip || Unpaved(road.Kind) || road.Kind >= RoadKind.Rally || Joined(skip, r, x, z))
							{
								continue;
							}
							int k = (int)(uint)item;
							if (!Across(road, k, x, z, out double t, out double d) || !DrawnAt(road, k, t, x, z))
							{
								continue;
							}
							// At a T the road carrying on is drawn over the one ending on it, whichever is the bigger.
							if (skip >= 0 && Tee(road, k, t, skip, x, z, out bool ends))
							{
								over = !ends;
							}
							if (!over)
							{
								continue;
							}
							double inside = d - (Widened(road, k, t) - inset);
							if (inside < 0.0 && ((int)road.Kind < bestKind || ((int)road.Kind == bestKind && inside < best)))
							{
								best = inside;
								bestKind = (int)road.Kind;
								y = road.Y[k] + (road.Y[k + 1] - road.Y[k]) * t;
								found = r;
							}
						}
					}
				}
				return found;
			}

			/// <summary>
			/// Whether (x, z), on road <paramref name="road"/>'s piece k at t and part of road <paramref name="skip"/>, is at a T between
			/// the two: one of them ends there on the other, which carries on well past it both ways. <paramref name="ends"/>: it is
			/// <paramref name="road"/> that ends. A street ending on a back lane cut the lane across its whole width under the street's
			/// end, which covers only the half past the lane's middle: a strip of ground across the lane (Westhaven, node 172). Not the
			/// trunk, which is never cut for a road ending on it and never ends on one but at a tunnel.
			/// </summary>
			internal static bool TeeAt(Road road, int k, double t, int skip, double x, double z, out bool ends)
			{
				return Tee(road, k, t, skip, x, z, out ends);
			}

			private static bool Tee(Road road, int k, double t, int skip, double x, double z, out bool ends)
			{
				ends = false;
				Road own = Roads[skip];
				if (road.Kind == RoadKind.Trunk || own.Kind == RoadKind.Trunk || own.Kind >= RoadKind.Rally || Unpaved(own.Kind))
				{
					return false;
				}
				double s = road.S[k] + (road.S[k + 1] - road.S[k]) * t, length = road.S[road.Count - 1];
				double roadEnd = Math.Min(s, length - s);
				double ownEnd = double.MaxValue;
				foreach (int e in new[] { 0, own.Count - 1 })
				{
					double dx = own.X[e] - x, dz = own.Z[e] - z;
					ownEnd = Math.Min(ownEnd, Math.Sqrt(dx * dx + dz * dz));
				}
				// One ends within the other's width of the place, the other carries on past it by well more than that.
				double near = Math.Max(road.Half, own.Half) + Flare + 4.0, far = near + 20.0;
				if (roadEnd < near && ownEnd > far)
				{
					ends = true;
					return true;
				}
				return ownEnd < near && roadEnd > far;
			}

			/// <summary>The nearest point of road <paramref name="r"/> to (x, z) within <paramref name="reach"/>: its distance, and its segment and fraction along it.</summary>
			internal bool Nearest(int r, double x, double z, double reach, out double d, out int segment, out double along)
			{
				Road road = Roads[r];
				d = double.MaxValue;
				segment = 0;
				along = 0.0;
				for (int j = Cell(z - reach); j <= Cell(z + reach); j++)
				{
					for (int i = Cell(x - reach); i <= Cell(x + reach); i++)
					{
						if (!grid.TryGetValue(Key(i, j), out List<long> list))
						{
							continue;
						}
						foreach (long item in list)
						{
							if ((int)(item >> 32) != r)
							{
								continue;
							}
							int k = (int)(uint)item;
							Lines.Project(road.X, road.Z, k, x, z, out double t, out double dist);
							if (dist < d)
							{
								d = dist;
								segment = k;
								along = t;
							}
						}
					}
				}
				return d <= reach;
			}

			/// <summary>Where (x, z) projects onto segment k of the road, false if beyond the road's first or last sample.</summary>
			private static bool Across(Road road, int k, double x, double z, out double t, out double d)
			{
				double ax = road.X[k], az = road.Z[k];
				double sx = road.X[k + 1] - ax, sz = road.Z[k + 1] - az;
				double len2 = sx * sx + sz * sz;
				t = len2 > 0.0 ? ((x - ax) * sx + (z - az) * sz) / len2 : 0.0;
				d = 0.0;
				if ((k == 0 && t < 0.0) || (k == road.Count - 2 && t > 1.0))
				{
					return false;
				}
				t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
				double px = ax + sx * t - x, pz = az + sz * t - z;
				d = Math.Sqrt(px * px + pz * pz);
				return true;
			}

			/// <summary>
			/// Where segment (ax, az)-(bx, bz) first crosses a road (except road <paramref name="skip"/>, and roads smaller than
			/// <paramref name="smallest"/>), with that road's height there.
			/// </summary>
			internal bool Intersect(double ax, double az, double bx, double bz, int skip, out double ix, out double iz, out double iy, RoadKind smallest = RoadKind.Climb)
			{
				ix = iz = iy = 0.0;
				double bestT = 2.0;
				for (int j = Math.Min(Cell(az), Cell(bz)); j <= Math.Max(Cell(az), Cell(bz)); j++)
				{
					for (int i = Math.Min(Cell(ax), Cell(bx)); i <= Math.Max(Cell(ax), Cell(bx)); i++)
					{
						if (!grid.TryGetValue(Key(i, j), out List<long> list))
						{
							continue;
						}
						foreach (long item in list)
						{
							int r = (int)(item >> 32);
							if (r == skip || Roads[r].Kind > smallest)
							{
								continue;
							}
							Road road = Roads[r];
							int k = (int)(uint)item;
							if (Cross(ax, az, bx, bz, road.X[k], road.Z[k], road.X[k + 1], road.Z[k + 1], out double t, out double u) && t > 1e-6 && t < bestT)
							{
								bestT = t;
								ix = ax + (bx - ax) * t;
								iz = az + (bz - az) * t;
								iy = road.Y[k] + (road.Y[k + 1] - road.Y[k]) * u;
								Hit = r;
							}
						}
					}
				}
				return bestT <= 1.0;
			}

			/// <summary>
			/// Where the new road crosses roads already built, it is pinned to their height there, so the two meet level. Pins closer than
			/// 12 samples to one already pinned are skipped.
			/// </summary>
			internal void Crossings(Road road, List<(int idx, double y)> pins)
			{
				for (int i = 0; i + 1 < road.Count; i++)
				{
					if (Intersect(road.X[i], road.Z[i], road.X[i + 1], road.Z[i + 1], -1, out double _, out double _, out double iy))
					{
						bool close = false;
						foreach ((int idx, double _) in pins)
						{
							if (Math.Abs(idx - i) < 12)
							{
								close = true;
								break;
							}
						}
						if (!close)
						{
							pins.Add((i, iy));
						}
					}
				}
				pins.Sort((p, q) => p.idx.CompareTo(q.idx));
			}

			internal static bool Cross(double ax, double az, double bx, double bz, double cx, double cz, double dx, double dz, out double t, out double u)
			{
				t = u = 0.0;
				double den = (bx - ax) * (dz - cz) - (bz - az) * (dx - cx);
				if (den == 0.0)
				{
					return false;
				}
				t = ((cx - ax) * (dz - cz) - (cz - az) * (dx - cx)) / den;
				u = ((cx - ax) * (bz - az) - (cz - az) * (bx - ax)) / den;
				return t >= 0.0 && t <= 1.0 && u >= 0.0 && u <= 1.0;
			}
		}

		// ---- routing -----------------------------------------------------------------------------------------------

		/// <summary>
		/// A* (or Dijkstra, to reach the nearest road) over a 100-unit grid of <see cref="WorldGen.Base"/>. A step costs its length times
		/// (1 + steepness (grade / soft)^2) for the road's class; water is closed, and so is the edge wall; crossing a river costs a
		/// bridge (dearer for small roads); stepping along a road of the same class or bigger costs a third, so roads share the way; and
		/// the trunk road pays to go through a town (it bypasses them). Ties are broken by cell number, so the result is the same on
		/// every machine.
		/// </summary>
		private sealed class Router
		{
			private const double Size = 100.0;
			private const int N = 320;
			private const double Min = -N * Size / 2.0;
			private readonly double[] h = new double[N * N];
			private readonly bool[] closed = new bool[N * N];
			private readonly double[] river = new double[N * N];
			private readonly bool[] core = new bool[N * N];
			/// <summary>Inside a town or village (not a hamlet): closed to the back roads' links off its roads.</summary>
			private readonly bool[] town = new bool[N * N];
			/// <summary>The biggest road class through each cell (smallest number), or 255.</summary>
			private readonly byte[] road = new byte[N * N];

			internal Router()
			{
				double limit = WorldGen.Half - WorldGen.WallDepth - 300.0;
				for (int c = 0; c < N * N; c++)
				{
					double x = X(c), z = Z(c);
					h[c] = WorldGen.Base(x, z);
					closed[c] = Math.Abs(x) > limit || z > limit || !double.IsNaN(Rivers.SurfaceAt(x, z)) || Circuit.Fenced(x, z, 60.0) || Rally.Fenced(x, z, 150.0) || HillClimb.Fenced(x, z, HillClimb.Fence);
					road[c] = 255;
					foreach (Places.Place p in Places.All)
					{
						double d2 = (p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z);
						if (p.Kind == PlaceKind.Town && d2 < p.Radius * p.Radius * 0.6)
						{
							core[c] = true;
						}
						if (p.Kind != PlaceKind.Hamlet && d2 < p.Radius * p.Radius)
						{
							town[c] = true;
						}
					}
				}
				foreach (Rivers.River r in Rivers.All)
				{
					for (int i = 0; i < r.Count; i++)
					{
						int c = Index(r.X[i], r.Z[i]);
						if (c >= 0)
						{
							river[c] = Math.Max(river[c], r.Half[i]);
						}
					}
				}
			}

			internal double X(int c)
			{
				return Min + (c % N + 0.5) * Size;
			}

			internal double Z(int c)
			{
				return Min + (c / N + 0.5) * Size;
			}

			internal bool OnRoad(int c)
			{
				return road[c] != 255;
			}

			private static int Index(double x, double z)
			{
				int i = (int)Math.Floor((x - Min) / Size);
				int j = (int)Math.Floor((z - Min) / Size);
				return i < 0 || j < 0 || i >= N || j >= N ? -1 : j * N + i;
			}

			/// <summary>Marks cell c as on a road of class <paramref name="kind"/>.</summary>
			internal void Mark(int c, RoadKind kind)
			{
				road[c] = (byte)Math.Min(road[c], (int)kind);
			}

			/// <summary>Marks the cells a built road runs through with its class.</summary>
			internal void Mark(Road built)
			{
				for (int i = 0; i < built.Count; i++)
				{
					int c = Index(built.X[i], built.Z[i]);
					if (c >= 0)
					{
						road[c] = (byte)Math.Min(road[c], (int)built.Kind);
					}
				}
			}

			/// <summary>
			/// The cells from (ax, az) to (bx, bz); or, with <paramref name="joins"/> 0 or more, to the nearest cell with a road of that
			/// class or bigger. Null if there is no way. <paramref name="share"/> is what a step along a road costs over its length;
			/// with <paramref name="offTowns"/>, the ground of towns and villages is closed off their roads.
			/// </summary>
			internal List<int> Find(RoadKind kind, double ax, double az, double bx, double bz, int joins, double share = 0.33, bool offTowns = false)
			{
				int start = Index(ax, az);
				int goal = joins >= 0 ? -1 : Index(bx, bz);
				if (start < 0 || (joins < 0 && goal < 0))
				{
					return null;
				}
				Class cl = Classes[(int)kind];
				double[] g = new double[N * N];
				int[] from = new int[N * N];
				for (int k = 0; k < g.Length; k++)
				{
					g[k] = double.MaxValue;
					from[k] = -1;
				}
				Heap open = new Heap();
				g[start] = 0.0;
				open.Push(Guess(start, goal), start);
				int reached = -1;
				while (open.Count > 0)
				{
					int cur = open.Pop(out double f);
					if (f > g[cur] + Guess(cur, goal) + 1e-9)
					{
						continue;
					}
					if (cur == goal || (joins >= 0 && cur != start && road[cur] <= joins))
					{
						reached = cur;
						break;
					}
					int ci = cur % N, cj = cur / N;
					for (int dj = -1; dj <= 1; dj++)
					{
						for (int di = -1; di <= 1; di++)
						{
							if (di == 0 && dj == 0)
							{
								continue;
							}
							int ni = ci + di, nj = cj + dj;
							if (ni < 0 || nj < 0 || ni >= N || nj >= N)
							{
								continue;
							}
							int next = nj * N + ni;
							if ((closed[next] || (offTowns && town[next] && road[next] == 255)) && next != goal)
							{
								continue;
							}
							double len = (di != 0 && dj != 0) ? Size * 1.4142135623730951 : Size;
							double cost;
							if (road[next] <= (int)kind && road[cur] <= (int)kind)
							{
								cost = len * share;
							}
							else
							{
								double grade = Math.Abs(h[next] - h[cur]) / len / cl.Soft;
								cost = len * (1.0 + cl.Steep * grade * grade);
								if (river[next] > 0.0 && road[next] == 255)
								{
									cost += len * (3.0 + river[next] / 4.0) * (kind >= RoadKind.Lane ? 3.0 : 1.0);
								}
								if (kind == RoadKind.Trunk && core[next])
								{
									cost += len * 3.0;
								}
							}
							double total = g[cur] + cost;
							if (total < g[next])
							{
								g[next] = total;
								from[next] = cur;
								open.Push(total + Guess(next, goal), next);
							}
						}
					}
				}
				if (reached < 0)
				{
					return null;
				}
				List<int> path = new List<int>();
				for (int c = reached; c >= 0; c = from[c])
				{
					path.Add(c);
					if (c == start)
					{
						break;
					}
				}
				path.Reverse();
				return path;
			}

			private double Guess(int a, int b)
			{
				if (b < 0)
				{
					return 0.0;
				}
				double dx = (a % N - b % N) * Size;
				double dz = (a / N - b / N) * Size;
				return Math.Sqrt(dx * dx + dz * dz) * 0.33;
			}
		}
	}
}
