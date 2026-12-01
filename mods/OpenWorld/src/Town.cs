using System;
using System.Collections.Generic;

namespace HalfGripOpenWorld
{
	internal enum LotKind
	{
		/// <summary>The main town's shopping centre: a big low building behind a large car park.</summary>
		Retail = 0,
		/// <summary>A shop with a row of parking bays in front.</summary>
		Shop = 1,
		/// <summary>A metal-clad workshop behind a concrete yard.</summary>
		Workshop = 2,
		/// <summary>A filling station: a forecourt under a canopy, a kiosk behind.</summary>
		Garage = 3,
		/// <summary>The rally stage's service area: a gravel yard beside its straight, with the teams' vans and awnings at the back.</summary>
		Service = 4,
		/// <summary>The hill climb's paddock: a tarmac yard beside its start straight, with the competitors' vans and trailers at the back.</summary>
		Paddock = 5,
		/// <summary>The hill climb's turning area: a tarmac apron beside the top of the road, where the cars turn to come back down.</summary>
		Turning = 6,
		/// <summary>A town's market place: a paved square opening off the high street near the middle, a market cross and stalls on it, shops facing it from behind.</summary>
		Market = 7,
		/// <summary>
		/// A car park: aisles back from the road with painted bays either side, by a high street, the main town's offices or a village
		/// church: where the cars that come to them stand (sized to them, see <see cref="Town.CarParks"/>).
		/// </summary>
		CarPark = 8,
		/// <summary>
		/// Shoopz, the filling station at the spawn: a level lot beside the main town's road in, a canopy over six pump islands by the road,
		/// two rows of bays nosed in towards the store behind (every player's start, <see cref="Town.SpawnBay"/>), the store at the back.
		/// Kept from the traffic (no place to go to, no bays to park in).
		/// </summary>
		Shoopz = 9,
	}

	/// <summary>
	/// The town fabric that needs more room than a house plot: a retail park at the main town's edge and small businesses along the
	/// main roads at the edges of towns and villages, each a lot with a flat drivable surface (car park, yard or forecourt) between the
	/// road and its building. Laid out once with the roads, in a fixed order, so every machine gets the same.
	///
	/// A lot's surface is a mesh (see <see cref="Buildings"/>), not paint on the ground: the ground texture's pixels are 2 units, far too
	/// coarse for bay lines. The ground under a lot is levelled just under that surface (<see cref="Ground"/>) and blends back to the land
	/// round it, the way a road's bed does, so the surface lies flat on it and meets the road's verge.
	/// </summary>
	internal static class Town
	{
		internal sealed class Lot
		{
			public LotKind Kind;
			public int Road;
			/// <summary>World x, z of the lot's middle.</summary>
			public double X;
			public double Z;
			/// <summary>Along the road (unit); away from the road is (-Dz, Dx).</summary>
			public double Dx;
			public double Dz;
			/// <summary>Width along the road and depth away from it.</summary>
			public double W;
			public double D;
			/// <summary>Height of the lot's surface at its middle, from sea level (add <see cref="Network.Lift"/> for the scene).</summary>
			public double Y;
			/// <summary>The surface's rise per unit along the road: a lot is level across, but follows its road's grade along it.</summary>
			public double Grade;
			public ulong Hash;
			public string Place;
			/// <summary>A car park's bays kept for the households near it whose cars don't all fit at their door (its share of its place's residents' bays, <see cref="CarParks"/>); the traffic reserves them as it needs (<see cref="Traffic"/>).</summary>
			public int Residents;
			/// <summary>
			/// Where the foot of the road's verge runs in front of the lot, as v (0 at the lot's front, less in front of it), every
			/// <see cref="FrontStep"/> along from the left edge of its pad: the lot's surface reaches forward to it.
			/// </summary>
			public double[] Foot;
		}

		/// <summary>Spacing along a lot's front of its <see cref="Lot.Foot"/> samples.</summary>
		internal const double FrontStep = 4.0;

		internal static readonly List<Lot> Lots = new List<Lot>();

		/// <summary>How far the levelled ground reaches past a lot's sides and back (the front meets the foot of the road's verge).</summary>
		internal const double Pad = 6.0;

		/// <summary>How far under a lot's surface its ground is levelled.</summary>
		internal const double Bed = 0.12;

		/// <summary>Spacing of the spots looked at along a main road.</summary>
		private const double Spacing = 40.0;

		private static readonly ulong Salt = Noise.Mix(WorldGen.Seed + 701);

		/// <summary>Width, depth and how far the ground under it may stray from the road's height, by kind.</summary>
		internal static void Size(LotKind kind, out double w, out double d, out double rough)
		{
			switch (kind)
			{
				case LotKind.Retail: w = 220.0; d = 200.0; rough = 9.0; return;
				case LotKind.Shop: w = 48.0; d = 50.0; rough = 5.0; return;
				case LotKind.Workshop: w = 56.0; d = 62.0; rough = 5.0; return;
				case LotKind.Service: w = Rally.ServiceW; d = Rally.ServiceD; rough = 7.0; return;
				case LotKind.Paddock: w = HillClimb.PaddockW; d = HillClimb.PaddockD; rough = 9.0; return;
				case LotKind.Turning: w = HillClimb.TurnW; d = HillClimb.TurnD; rough = 9.0; return;
				case LotKind.Market: w = 150.0; d = 70.0; rough = 5.0; return;
				// The biggest (each lot's own size is kept on it, Lot.W and Lot.D).
				case LotKind.CarPark: w = CarParkWidth(CarParkAisles); d = CarParkDepth(CarParkMost); rough = 5.0; return;
				case LotKind.Shoopz: w = ShoopzW; d = ShoopzD; rough = 9.0; return;
				default: w = 64.0; d = 64.0; rough = 5.0; return;
			}
		}

		/// <summary>
		/// Where a lot's building stands, in the lot's frame: <paramref name="w"/> wide, centred along the road, from <paramref name="v0"/>
		/// back from the lot's front, <paramref name="d"/> deep. In front of it is the car park, yard or forecourt.
		/// </summary>
		internal static void Building(LotKind kind, out double w, out double v0, out double d)
		{
			switch (kind)
			{
				case LotKind.Retail: w = 170.0; v0 = 128.0; d = 66.0; return;
				case LotKind.Shop: w = 34.0; v0 = 26.0; d = 22.0; return;
				case LotKind.Workshop: w = 42.0; v0 = 26.0; d = 32.0; return;
				// No building: the yard is open to the back.
				case LotKind.Service: w = 0.0; v0 = Rally.ServiceD; d = 0.0; return;
				case LotKind.Paddock: w = 0.0; v0 = HillClimb.PaddockD; d = 0.0; return;
				case LotKind.Turning: w = 0.0; v0 = HillClimb.TurnD; d = 0.0; return;
				// Open to the back, where the shops facing it stand (see Buildings.Market).
				case LotKind.Market: w = 0.0; v0 = 70.0; d = 0.0; return;
				// No building: bays to the back.
				case LotKind.CarPark: w = 0.0; v0 = 1e4; d = 0.0; return;
				case LotKind.Shoopz: w = ShoopzStoreW; v0 = ShoopzStoreV; d = ShoopzStoreD; return;
				default: w = 26.0; v0 = 44.0; d = 16.0; return;
			}
		}

		/// <summary>Whether lot-frame point (u, v) is under the lot's building.</summary>
		internal static bool InBuilding(Lot lot, double u, double v)
		{
			Building(lot.Kind, out double w, out double v0, out double d);
			return Math.Abs(u) <= w * 0.5 && v >= v0 && v <= v0 + d;
		}

		/// <summary>Lays out the lots. Runs inside <see cref="Network"/>'s build, once the roads and their index are in.</summary>
		internal static void Build()
		{
			Lots.Clear();
			index = null;
			List<Lot> found = new List<Lot>();
			Dictionary<Places.Place, int> count = new Dictionary<Places.Place, int>();
			// Shoopz before anything else: the players start in its bays, so the spawn moves there (and the world's lift with it).
			Shoopz = PlaceShoopz(found);
			// Each town's market place, exactly where the town's plan kept ground for it (see Network.ReserveMarket).
			foreach ((Network.Road road, double mx, double mz, int side) in Network.Markets)
			{
				int r = Network.Roads.IndexOf(road);
				double s = Along(road, mx, mz, out double off);
				if (r < 0 || off > 2.0)
				{
					continue;
				}
				Network.Locate(road, s, out int i, out double t);
				double px = road.X[i] + (road.X[i + 1] - road.X[i]) * t, pz = road.Z[i] + (road.Z[i + 1] - road.Z[i]) * t;
				double py = road.Y[i] + (road.Y[i + 1] - road.Y[i]) * t;
				double len = Math.Max(1e-6, road.S[i + 1] - road.S[i]);
				double dx = (road.X[i + 1] - road.X[i]) / len, dz = (road.Z[i + 1] - road.Z[i]) / len;
				Lot lot = Fit(LotKind.Market, r, road, s, side, px, pz, py, dx * side, dz * side, Hash(r, (long)(s / Spacing), side), found);
				Places.Place place = Places.At(px, pz);
				if (lot == null || place == null)
				{
					continue;
				}
				lot.Place = place.Name;
				found.Add(lot);
			}
			int before = found.Count;
			// The retail park: the main town's, on the first spot along a main road at its edge where it fits.
			Places.Place main = Places.All.Count > 0 && Places.All[0].Kind == PlaceKind.Town ? Places.All[0] : null;
			if (main != null)
			{
				Walk(found, (r, k, side, place, from) =>
				{
					if (place != main || from < 0.6 || from > 1.05 || found.Count > before)
					{
						return null;
					}
					return LotKind.Retail;
				});
			}
			Walk(found, (r, k, side, place, from) =>
			{
				bool town = place.Kind == PlaceKind.Town;
				if (from < (town ? 0.55 : 0.35) || from > (town ? 0.98 : 0.95))
				{
					return null;
				}
				count.TryGetValue(place, out int n);
				if (n >= (town ? 8 : 2))
				{
					return null;
				}
				ulong h = Hash(r, k, side);
				if (Unit(h, 0) >= (town ? 0.5 : 0.45))
				{
					return null;
				}
				double pick = Unit(h, 1);
				return pick < 0.45 ? LotKind.Shop : pick < 0.75 ? LotKind.Workshop : LotKind.Garage;
			}, lot =>
			{
				Places.Place p = Places.At(lot.X, lot.Z) ?? main;
				count.TryGetValue(p, out int n);
				count[p] = n + 1;
			});
			CarParks(found);
			// The rally stage's service area, beside the middle of its straight on the outside of the loop (to the right of the way the
			// stage runs), its own track leaving from the back.
			Network.Road stage = Rally.Road;
			if (stage != null)
			{
				int r = Network.Roads.IndexOf(stage);
				Network.Locate(stage, Rally.ServiceS, out int i, out double t);
				double px = stage.X[i] + (stage.X[i + 1] - stage.X[i]) * t, pz = stage.Z[i] + (stage.Z[i + 1] - stage.Z[i]) * t;
				double py = stage.Y[i] + (stage.Y[i + 1] - stage.Y[i]) * t;
				double len = Math.Max(1e-6, stage.S[i + 1] - stage.S[i]);
				double dx = (stage.X[i + 1] - stage.X[i]) / len, dz = (stage.Z[i + 1] - stage.Z[i]) / len;
				int access = Network.RallyAccess != null ? Network.Roads.IndexOf(Network.RallyAccess) : -1;
				Lot lot = Fit(LotKind.Service, r, stage, Rally.ServiceS, -1, px, pz, py, -dx, -dz, Hash(r, 0, -1), found, access);
				if (lot != null)
				{
					lot.Place = "Rally stage";
					found.Add(lot);
				}
			}
			// The hill climb's paddock beside its start straight and turning area beside the top, each on whichever side it fits (the
			// right first).
			Network.Road climb = HillClimb.Road;
			if (climb != null)
			{
				int r = Network.Roads.IndexOf(climb);
				foreach ((LotKind kind, double s, string name) in new[] { (LotKind.Paddock, HillClimb.PaddockS, "Hill climb paddock"), (LotKind.Turning, HillClimb.TurnS, "Hill climb top") })
				{
					Network.Locate(climb, s, out int i, out double t);
					double px = climb.X[i] + (climb.X[i + 1] - climb.X[i]) * t, pz = climb.Z[i] + (climb.Z[i + 1] - climb.Z[i]) * t;
					double py = climb.Y[i] + (climb.Y[i + 1] - climb.Y[i]) * t;
					double len = Math.Max(1e-6, climb.S[i + 1] - climb.S[i]);
					double dx = (climb.X[i + 1] - climb.X[i]) / len, dz = (climb.Z[i + 1] - climb.Z[i]) / len;
					for (int side = -1; side <= 1; side += 2)
					{
						Lot lot = Fit(kind, r, climb, s, side, px, pz, py, dx * side, dz * side, Hash(r, (long)kind, side), found);
						if (lot != null)
						{
							lot.Place = name;
							found.Add(lot);
							break;
						}
					}
				}
			}
			Lots.AddRange(found);
			Index();
		}

		// ---- Shoopz ------------------------------------------------------------------------------------------------------------

		/// <summary>
		/// The filling station at the spawn (<see cref="LotKind.Shoopz"/>), or null if it found no room (the players then start on the road,
		/// as they did before it). Its layout, in the lot's frame (u along the road, v back from its front), as <see cref="Buildings"/> draws
		/// it and the spawn, the garage and meshcheck read it: a strip off the road; the canopy over six pump islands, each island running
		/// back from the road with a pump either end, the garage's circle beside the outermost on the left; the forecourt; a row of ten bays,
		/// an aisle and a second row of ten, every bay nosed in towards the store; a walk along the store's front; the store; a strip behind.
		/// Drives 25 wide down either side of the bays join the forecourt to the aisle.
		/// </summary>
		internal static Lot Shoopz;

		/// <summary>Where Shoopz went, or why it is missing, for the log and the preview.</summary>
		internal static string ShoopzReport = "";

		internal const double ShoopzW = 140.0, ShoopzD = 184.0;
		internal const double ShoopzCanopyV = 30.0, ShoopzCanopyW = 124.0, ShoopzCanopyD = 30.0;
		/// <summary>The pump islands: their middles along the road, their size (across, back from the road) and the curb's height.</summary>
		internal static readonly double[] ShoopzIslands = { -45.0, -27.0, -9.0, 9.0, 27.0, 45.0 };
		internal const double ShoopzIslandW = 2.4, ShoopzIslandD = 10.0;
		/// <summary>The garage's circle: beside the outermost island on the left, a car in it facing the road.</summary>
		internal const double ShoopzGarageU = -58.0;
		/// <summary>Where each row of bays starts back from the front (the bays run to v + <see cref="ShoopzBayLength"/>, noses there).</summary>
		internal const double ShoopzRowA = 66.0, ShoopzRowB = 104.0, ShoopzBayWidth = 9.0, ShoopzBayLength = 16.0;
		internal const int ShoopzPerRow = 10;
		internal const double ShoopzStoreW = 100.0, ShoopzStoreV = 126.0, ShoopzStoreD = 50.0;

		/// <summary>Every player's start: a bay each (the room's 20), the player's own first.</summary>
		internal const int SpawnBays = 2 * ShoopzPerRow;

		/// <summary>
		/// Bay <paramref name="n"/> (wrapping past <see cref="SpawnBays"/>) in the lot's frame, its middle: the row by the store first, then
		/// the other, each from the middle outwards, so a few players start side by side by the door.
		/// </summary>
		internal static void SpawnBayLocal(int n, out double u, out double v)
		{
			int m = ((n % SpawnBays) + SpawnBays) % SpawnBays;
			int row = m / ShoopzPerRow, k = m % ShoopzPerRow;
			// Middle outwards: 4, 5, 3, 6, 2, 7, 1, 8, 0, 9.
			int column = ShoopzPerRow / 2 - 1 + (k % 2 == 0 ? -(k / 2) : k / 2 + 1);
			u = -ShoopzPerRow * ShoopzBayWidth * 0.5 + ShoopzBayWidth * (column + 0.5);
			v = (row == 0 ? ShoopzRowB : ShoopzRowA) + ShoopzBayLength * 0.5;
		}

		/// <summary>World x, z of spawn bay <paramref name="n"/>'s middle (see <see cref="SpawnBayLocal"/>).</summary>
		internal static void SpawnBay(int n, out double x, out double z)
		{
			SpawnBayLocal(n, out double u, out double v);
			World(Shoopz, u, v, out x, out z);
		}

		/// <summary>
		/// Lays out Shoopz beside the main town's road in (<see cref="Network.SpawnOnLink"/> put the spawn on it, in its right-hand lane):
		/// the spot nearest the spawn along that road where it fits, the west side first; and moves the spawn into its first bay, facing
		/// the store, and the world's lift with it (that bay's surface at 0.5 in the scene). It follows its road's grade along it as any lot
		/// does, so its bays are not all at one height: the players' cars are put at each bay's own (<see cref="MultiplayerLink"/>).
		/// </summary>
		private static Lot PlaceShoopz(List<Lot> found)
		{
			// The road the spawn is on: the main road nearest it (none if the spawn stayed on the trunk).
			int r = -1;
			double s0 = 0.0, best = 12.0;
			for (int k = 0; k < Network.Roads.Count; k++)
			{
				Network.Road road = Network.Roads[k];
				if (road.Kind != RoadKind.Primary)
				{
					continue;
				}
				double s = Along(road, Network.SpawnX, Network.SpawnZ, out double off);
				if (off < best)
				{
					best = off;
					r = k;
					s0 = s;
				}
			}
			if (r < 0)
			{
				ShoopzReport = "no main road at the spawn; the players start on the road";
				return null;
			}
			Network.Road at = Network.Roads[r];
			for (int step = 0; step <= 160; step++)
			{
				double s = s0 + (step % 2 == 0 ? 1.0 : -1.0) * ((step + 1) / 2) * 10.0;
				if (s < 0.0 || s > at.S[at.Count - 1])
				{
					continue;
				}
				Network.Locate(at, s, out int i, out double t);
				double px = at.X[i] + (at.X[i + 1] - at.X[i]) * t, pz = at.Z[i] + (at.Z[i + 1] - at.Z[i]) * t;
				double py = at.Y[i] + (at.Y[i + 1] - at.Y[i]) * t;
				double len = Math.Max(1e-6, at.S[i + 1] - at.S[i]);
				double dx = (at.X[i + 1] - at.X[i]) / len, dz = (at.Z[i + 1] - at.Z[i]) / len;
				// The side whose way back from the road runs west first: away from the road is (-dz, dx) times the side.
				int first = dz >= 0.0 ? 1 : -1;
				for (int pass = 0; pass < 2; pass++)
				{
					int side = pass == 0 ? first : -first;
					Lot lot = Fit(LotKind.Shoopz, r, at, s, side, px, pz, py, dx * side, dz * side, Hash(r, 9000, side), found);
					if (lot == null)
					{
						continue;
					}
					lot.Place = Names.Shoopz;
					found.Add(lot);
					Shoopz = lot;
					SpawnBayLocal(0, out double u0, out double _);
					SpawnBay(0, out double sx, out double sz);
					Network.SpawnX = sx;
					Network.SpawnZ = sz;
					Network.SpawnDirX = -lot.Dz;
					Network.SpawnDirZ = lot.Dx;
					Network.SpawnY = Surface(lot, u0);
					Network.Lift = 0.5 - Network.SpawnY;
					ShoopzReport = "at (" + lot.X.ToString("0") + ", " + lot.Z.ToString("0") + "), " + (s - s0).ToString("0") + " along " + at.Name + " from the spawn, " + (lot.Dz > 0.0 ? "west" : "east") + " side, grade " + (lot.Grade * 100.0).ToString("0.0") + "%";
					return lot;
				}
			}
			ShoopzReport = "no room beside the spawn's road; the players start on the road";
			return null;
		}

		// ---- car parks ---------------------------------------------------------------------------------------------------------

		/// <summary>
		/// A car park's layout: aisles running back from the road, open to it at the front, each with a column of bays either side, nose in
		/// across the aisle; every bay is backed out of into its aisle, turned in it and driven down it to the road, and driven into the
		/// same way back (the ways a car drives, Manoeuvre, are a few arcs and straights: bays in rows along the road would leave the back
		/// row's cars a drive round the rows' ends). A bay's width along its column and length across it (as <see cref="Buildings"/> paints
		/// them), the aisle's width, the strip in front of the first bays (room to turn in off the road), behind the last, and at each side.
		/// </summary>
		internal const double CarParkBay = 9.0, CarParkBayLength = 16.0, CarParkAisle = 20.0, CarParkFront = 20.0, CarParkBack = 6.0, CarParkSide = 2.0;

		/// <summary>The most bays in a column, and the fewest (a lot shallower than that isn't worth laying out); the most aisles.</summary>
		internal const int CarParkMost = 10, CarParkFewest = 4, CarParkAisles = 2;

		/// <summary>The width of one aisle with its two columns of bays.</summary>
		internal const double CarParkUnit = 2.0 * CarParkBayLength + CarParkAisle;

		/// <summary>A car park's width for <paramref name="aisles"/> aisles.</summary>
		internal static double CarParkWidth(int aisles)
		{
			return aisles * CarParkUnit + 2.0 * CarParkSide;
		}

		/// <summary>A car park's depth for <paramref name="perColumn"/> bays in each column.</summary>
		internal static double CarParkDepth(int perColumn)
		{
			return CarParkFront + perColumn * CarParkBay + CarParkBack;
		}

		/// <summary>A car park's aisles (from its width) and bays in each column (from its depth).</summary>
		internal static void CarParkRows(Lot lot, out int aisles, out int perColumn)
		{
			aisles = (int)Math.Floor((lot.W - 2.0 * CarParkSide) / CarParkUnit + 1e-6);
			perColumn = (int)Math.Floor((lot.D - CarParkFront - CarParkBack) / CarParkBay + 1e-6);
		}

		/// <summary>Where aisle <paramref name="k"/> of a car park starts along it (its left column's outer edge), in the lot's frame.</summary>
		internal static double CarParkAisleU(Lot lot, int k)
		{
			return -lot.W * 0.5 + CarParkSide + k * CarParkUnit;
		}

		/// <summary>
		/// The cars at once a place's high street, offices and church may bring, from what is there (the plots along its roads, as
		/// <see cref="Plots"/> lays them out): about 1.5 for each office tower, 0.7 for each shop with rooms over it on the high street, 2 for a
		/// village church; worked out from the traffic's plans over 29 race seeds, weekends among them (the most at once in Kingsbridge 97,
		/// Westhaven 11, a village 6).
		/// </summary>
		private static double CarParkDemand(Places.Place place, int towers, int high)
		{
			return 1.5 * towers + 0.7 * high + (place.Kind == PlaceKind.Village ? 2.0 : 0.0);
		}

		/// <summary>
		/// The car parks: for every town and village, enough bays for the cars its high street, offices and church bring at once (and half
		/// as many again, so a car park is all but never full; 12 at least), in one car park or more on its roads nearest its middle, each
		/// on the first spot along a road (a paved one through the place) where it fits. The biggest first: two aisles, then one, as deep as
		/// what is left needs. What the traffic parks there is <see cref="Traffic"/>'s (the bays as drawn).
		/// </summary>
		private static void CarParks(List<Lot> found)
		{
			// The plots along every road, counted by place: towers and high-street shops (whether a house then fits doesn't matter here).
			Dictionary<Places.Place, (int towers, int high)> counts = new Dictionary<Places.Place, (int, int)>();
			Dictionary<Places.Place, double> residents = new Dictionary<Places.Place, double>();
			List<Plots.Plot> plots = new List<Plots.Plot>();
			for (int r = 0; r < Network.Roads.Count; r++)
			{
				Network.Road road = Network.Roads[r];
				for (int i = 0; i + 1 < road.Count; i++)
				{
					plots.Clear();
					Plots.Along(r, road, i, plots);
					foreach (Plots.Plot p in plots)
					{
						if (p.Towers || p.High)
						{
							counts.TryGetValue(p.Place, out (int towers, int high) c);
							counts[p.Place] = (c.towers + (p.Towers ? 1 : 0), c.high + (p.High ? 1 : 0));
						}
						if (p.Terrace && !p.Towers)
						{
							residents.TryGetValue(p.Place, out double rn);
							residents[p.Place] = rn + ResidentsOf(road.Kind);
						}
					}
				}
			}
			foreach (Places.Place place in Places.All)
			{
				if (place.Kind == PlaceKind.Hamlet)
				{
					continue;
				}
				counts.TryGetValue(place, out (int towers, int high) c);
				residents.TryGetValue(place, out double res);
				int day = Math.Max(12, (int)Math.Ceiling(CarParkDemand(place, c.towers, c.high) * 1.5)), forResidents = (int)Math.Ceiling(res * 1.15);
				int need = day + forResidents;
				List<Lot> mine = new List<Lot>();
				// The spots to try: along the place's paved roads near its middle, a spot every 20, both sides, nearest the middle first.
				double reach = place.Radius * (place.Kind == PlaceKind.Town ? 0.45 : 0.8);
				List<(double d, int r, double s, int side)> spots = new List<(double, int, double, int)>();
				for (int r = 0; r < Network.Roads.Count; r++)
				{
					Network.Road road = Network.Roads[r];
					if (road.Kind == RoadKind.Trunk || road.Kind > RoadKind.Lane || Network.CutWhole(road))
					{
						continue;
					}
					double length = road.S[road.Count - 1];
					for (long k = 1; k * 20.0 < length - 20.0; k++)
					{
						Network.Locate(road, k * 20.0, out int i, out double t);
						if (road.Bridge[i] || road.Bridge[i + 1])
						{
							continue;
						}
						double px = road.X[i] + (road.X[i + 1] - road.X[i]) * t, pz = road.Z[i] + (road.Z[i + 1] - road.Z[i]) * t;
						double d = Math.Sqrt((px - place.X) * (px - place.X) + (pz - place.Z) * (pz - place.Z));
						double sx = px - Network.SpawnX, sz = pz - Network.SpawnZ;
						if (d > reach || sx * sx + sz * sz < 300.0 * 300.0)
						{
							continue;
						}
						spots.Add((d, r, k * 20.0, -1));
						spots.Add((d, r, k * 20.0, 1));
					}
				}
				spots.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : a.r != b.r ? a.r.CompareTo(b.r) : a.s != b.s ? a.s.CompareTo(b.s) : a.side.CompareTo(b.side));
				int have = 0;
				for (int n = 0; n < 12 && have < need; n++)
				{
					int left = need - have;
					Lot lot = null;
					// The size wanted, then smaller ones: two aisles for 24 bays or more, else one, each as deep as what's left needs.
					List<(int aisles, int per)> sizes = new List<(int, int)>();
					if (left >= 24)
					{
						for (int per = Math.Min(CarParkMost, Math.Max(CarParkFewest, (left + 3) / 4)); per >= CarParkFewest; per--)
						{
							sizes.Add((2, per));
						}
					}
					for (int per = Math.Min(CarParkMost, Math.Max(CarParkFewest, (left + 1) / 2)); per >= CarParkFewest; per--)
					{
						sizes.Add((1, per));
					}
					foreach ((int aisles, int per) in sizes)
					{
						double w = CarParkWidth(aisles), dd = CarParkDepth(per);
						foreach ((double _, int r, double s, int side) in spots)
						{
							Network.Road road = Network.Roads[r];
							Network.Locate(road, s, out int i, out double t);
							double px = road.X[i] + (road.X[i + 1] - road.X[i]) * t, pz = road.Z[i] + (road.Z[i + 1] - road.Z[i]) * t;
							double py = road.Y[i] + (road.Y[i + 1] - road.Y[i]) * t;
							double len = Math.Max(1e-6, road.S[i + 1] - road.S[i]);
							double dx = (road.X[i + 1] - road.X[i]) / len, dz = (road.Z[i + 1] - road.Z[i]) / len;
							if (NearJunction(r, road, s, w * 0.5 + CarParkClear))
							{
								continue;
							}
							lot = Fit(LotKind.CarPark, r, road, s, side, px, pz, py, dx * side, dz * side, Hash(r, (long)(s / 20.0), side), found, -1, w, dd);
							if (lot != null)
							{
								break;
							}
						}
						if (lot != null)
						{
							have += 2 * aisles * per;
							break;
						}
					}
					if (lot == null)
					{
						break;
					}
					lot.Place = place.Name;
					found.Add(lot);
					mine.Add(lot);
				}
				// The residents' bays shared out over the place's car parks by their size (no more than leaves the day's need).
				int residentsHere = Math.Max(0, Math.Min(forResidents, have - day));
				for (int k = 0; k < mine.Count && have > 0; k++)
				{
					CarParkRows(mine[k], out int aisles, out int per);
					mine[k].Residents = residentsHere * 2 * aisles * per / have;
				}
			}
		}

		/// <summary>
		/// The cars at home a terrace house on a road of <paramref name="kind"/> may have no room for at its door, worked out from the traffic's
		/// homes: on a main road all of them (no kerb parking there: 1.9, a household's cars), on a full town street about half, on a back lane
		/// most (the kerb up on the sidewalk, but narrow), on a secondary road a few; they are the residents a place's car parks keep bays for.
		/// </summary>
		private static double ResidentsOf(RoadKind kind)
		{
			switch (kind)
			{
				case RoadKind.Primary: return 1.9;
				case RoadKind.Lane: return 0.8;
				case RoadKind.Street: return 0.6;
				case RoadKind.Secondary: return 0.5;
				default: return 0.0;
			}
		}

		/// <summary>
		/// How far along its road a car park keeps from a junction past each of its sides: its cars slow and pull up on the road in front of
		/// it, and turn in and out across it, clear of the junction's traffic.
		/// </summary>
		private const double CarParkClear = 45.0;

		/// <summary>Whether another road's paving (a junction, or the road's end meeting another) is on road <paramref name="r"/>'s line within <paramref name="reach"/> of <paramref name="s"/> along it, or the road ends there.</summary>
		private static bool NearJunction(int r, Network.Road road, double s, double reach)
		{
			double length = road.S[road.Count - 1];
			if (s - reach < 0.0 || s + reach > length)
			{
				return true;
			}
			for (double a = s - reach; a <= s + reach; a += 4.0)
			{
				Network.Locate(road, a, out int i, out double t);
				double x = road.X[i] + (road.X[i + 1] - road.X[i]) * t, z = road.Z[i] + (road.Z[i + 1] - road.Z[i]) * t;
				if (Network.OnOtherPaving(x, z, r))
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Goes along every main road through a town or village, a spot every <see cref="Spacing"/> on each side, asking
		/// <paramref name="want"/> what (if anything) to put there, and keeps each lot that fits.
		/// </summary>
		private static void Walk(List<Lot> found, Func<int, long, int, Places.Place, double, LotKind?> want, Action<Lot> taken = null)
		{
			for (int r = 0; r < Network.Roads.Count; r++)
			{
				Network.Road road = Network.Roads[r];
				if (road.Kind != RoadKind.Primary && road.Kind != RoadKind.Secondary)
				{
					continue;
				}
				double length = road.S[road.Count - 1];
				for (long k = 1; k * Spacing < length - Spacing; k++)
				{
					Network.Locate(road, k * Spacing, out int i, out double t);
					if (road.Bridge[i] || road.Bridge[i + 1])
					{
						continue;
					}
					double px = road.X[i] + (road.X[i + 1] - road.X[i]) * t, pz = road.Z[i] + (road.Z[i + 1] - road.Z[i]) * t;
					Places.Place place = Places.At(px, pz);
					if (place == null || place.Kind == PlaceKind.Hamlet)
					{
						continue;
					}
					// Not by the start grid, where the cars stand.
					double sx = px - Network.SpawnX, sz = pz - Network.SpawnZ;
					if (sx * sx + sz * sz < 300.0 * 300.0)
					{
						continue;
					}
					double from = Math.Sqrt((px - place.X) * (px - place.X) + (pz - place.Z) * (pz - place.Z)) / place.Radius;
					double len = Math.Max(1e-6, road.S[i + 1] - road.S[i]);
					double dx = (road.X[i + 1] - road.X[i]) / len, dz = (road.Z[i + 1] - road.Z[i]) / len;
					double py = road.Y[i] + (road.Y[i + 1] - road.Y[i]) * t;
					for (int side = -1; side <= 1; side += 2)
					{
						LotKind? kind = want(r, k, side, place, from);
						if (kind == null)
						{
							continue;
						}
						Lot lot = Fit(kind.Value, r, road, k * Spacing, side, px, pz, py, dx * side, dz * side, Hash(r, k, side), found);
						if (lot != null)
						{
							lot.Place = place.Name;
							found.Add(lot);
							taken?.Invoke(lot);
						}
					}
				}
			}
		}

		/// <summary>
		/// A lot of the given kind beside road <paramref name="r"/> at (px, pz), its front at the outer edge of the road's verge, if it fits:
		/// clear of every other road (each road keeps its own side of a block, as with houses), out of the water, on ground near the road's
		/// height, and clear of the lots already laid out.
		/// </summary>
		private static Lot Fit(LotKind kind, int r, Network.Road road, double s, int side, double px, double pz, double py, double ax, double az, ulong h, List<Lot> found, int also = -1, double width = 0.0, double depth = 0.0)
		{
			Size(kind, out double w, out double d, out double rough);
			if (width > 0.0)
			{
				w = width;
				d = depth;
			}
			// Away from the road (left of the way the lot runs along it).
			double nx = -az, nz = ax;
			// Room along the road for the lot and its pad (a car park), or a lot's width each way (the others, as they always were).
			double room = kind == LotKind.CarPark ? w * 0.5 + Pad + FrontStep : w;
			if (s - room < 0.0 || s + room > road.S[road.Count - 1])
			{
				return null;
			}
			// Where the road's line runs past the lot's front (and its pad), as offsets towards the lot from (px, pz): the lot stands back
			// behind the outermost, its front a straight line, and the strip between it and the verge's foot elsewhere is part of the lot.
			int count = (int)Math.Ceiling((w + 2.0 * Pad) / FrontStep) + 1;
			double[] line = new double[count];
			Network.Locate(road, s - w, out int first, out double _);
			Network.Locate(road, s + w, out int last, out double _);
			double most = double.MinValue, least = double.MaxValue;
			for (int k = 0; k < count; k++)
			{
				double u = -w * 0.5 - Pad + k * FrontStep;
				bool hit = false;
				for (int i = first; i <= last && !hit; i++)
				{
					double ua = (road.X[i] - px) * ax + (road.Z[i] - pz) * az, ub = (road.X[i + 1] - px) * ax + (road.Z[i + 1] - pz) * az;
					if ((ua - u) * (ub - u) <= 0.0 && ua != ub)
					{
						double t = (u - ua) / (ub - ua);
						line[k] = (road.X[i] + (road.X[i + 1] - road.X[i]) * t - px) * nx + (road.Z[i] + (road.Z[i + 1] - road.Z[i]) * t - pz) * nz;
						hit = true;
					}
				}
				if (!hit)
				{
					return null;
				}
				most = Math.Max(most, line[k]);
				least = Math.Min(least, line[k]);
			}
			// A gentle bend only: the strip in front is at most 6 deep (Shoopz's 14: its frontage is long, and the road by the spawn wanders).
			if (most - least > (kind == LotKind.Shoopz ? 14.0 : 6.0))
			{
				return null;
			}
			// Beside a course's road (the rally stage, the hill climb) a hair further out: their lots stand by straights laid exactly
			// straight, so the lot's front is exactly the verge's width from the road's edge, and the test that keeps a lot 4 clear of
			// every road's edge failed on rounding there.
			double front = Network.Unpaved(road.Kind) || road.Kind == RoadKind.Climb ? Network.Verge + 0.05 : Network.Verge;
			double off = most + Network.Widened(road, s) + front + d * 0.5;
			double[] foot = new double[count];
			for (int k = 0; k < count; k++)
			{
				// The verge's foot, in the lot's frame (0 at its front, less in front of it).
				foot[k] = line[k] - most;
			}
			// Its surface a little over the road's shoulder (the road's bed, which the verge comes down to), so it meets the verge's foot;
			// beside the rally stage, a little over its pressed bed, which its soft edge comes down to.
			double y = py - (Network.Unpaved(road.Kind) ? Network.TrackDepth : Network.BedDepth) + 0.1;
			Lot lot = new Lot { Kind = kind, Road = r, X = px + nx * off, Z = pz + nz * off, Dx = ax, Dz = az, W = w, D = d, Y = y, Hash = h, Foot = foot };
			// The surface follows the road's grade along its front, so the front stays at the verge's foot all along: the road must run
			// about straight in height past it (not over a crest or through a dip), and not steeply.
			// u runs along the road on its right side (side 1), against it on its left.
			lot.Grade = (RoadY(road, s + side * w * 0.5) - RoadY(road, s - side * w * 0.5)) / w;
			if (Math.Abs(lot.Grade) > 0.07)
			{
				return null;
			}
			for (int k = 0; k <= 8; k++)
			{
				double u = w * (k / 8.0 - 0.5);
				if (Math.Abs(RoadY(road, s + side * u) - py - lot.Grade * u) > 0.3)
				{
					return null;
				}
			}
			// Its ground in front, out to the verge's foot, is levelled no more than 0.4 over the ground the roads leave (see Ground):
			// beside a road on an embankment that ground falls away down the bank, and the strip in front would sag under the surface.
			for (int k = 0; k < count; k++)
			{
				double u = -w * 0.5 - Pad + k * FrontStep;
				if (Math.Abs(u) > w * 0.5)
				{
					continue;
				}
				for (double v = foot[k]; v < 0.0; v += 2.0)
				{
					double x = lot.X + ax * u + nx * (v - d * 0.5), z = lot.Z + az * u + nz * (v - d * 0.5);
					if (Network.Ground(x, z, WorldGen.Base(x, z)) + 0.4 < Surface(lot, u) - Bed - 0.05)
					{
						return null;
					}
				}
			}
			double reach = Reach(lot);
			foreach (Lot other in found)
			{
				double ox = other.X - lot.X, oz = other.Z - lot.Z, need = reach + Reach(other) + 30.0;
				if (ox * ox + oz * oz < need * need)
				{
					return null;
				}
			}
			int nu = (int)Math.Ceiling((w + 2.0 * Pad) / 8.0), nv = (int)Math.Ceiling((d + Pad) / 8.0);
			for (int b = 0; b <= nv; b++)
			{
				double v = (d + Pad) * b / nv;
				for (int a = 0; a <= nu; a++)
				{
					double u = -w * 0.5 - Pad + (w + 2.0 * Pad) * a / nu;
					double x = lot.X + ax * u + nx * (v - d * 0.5), z = lot.Z + az * u + nz * (v - d * 0.5);
					bool inside = v <= d && Math.Abs(u) <= w * 0.5;
					// Its own road's edge is front + v away; every other road's must be further (but for the road it is let have behind it,
					// the rally service area's track), and 4 clear of the lot. Not in a park. A market place is an open square that streets
					// may run beside: every other road is only kept off its levelled ground and the bank round it (16 clear of the paving).
					bool clear = kind == LotKind.Market ? Network.Clear(x, z, r, inside ? 16.0 : 10.0) : Network.Claims(x, z, r, front + v, inside ? 4.0 : 0.5, also);
					if (!clear || Parks.At(x, z))
					{
						return null;
					}
					double g = Network.Ground(x, z, WorldGen.Base(x, z));
					// A car park keeps out of the water altogether, as the cars parked on it do (TrafficParking.Clear).
					if (Rivers.Water(x, z, out double level) && (g < level + 2.0 || kind == LotKind.CarPark))
					{
						return null;
					}
					if (Math.Abs(g - y - lot.Grade * u) > rough)
					{
						return null;
					}
				}
			}
			return lot;
		}

		/// <summary>How far along <paramref name="road"/> the point on it nearest (x, z) is, and how far off it (x, z) is.</summary>
		private static double Along(Network.Road road, double x, double z, out double off)
		{
			off = double.MaxValue;
			double best = 0.0;
			for (int i = 0; i < road.Count - 1; i++)
			{
				Lines.Project(road.X, road.Z, i, x, z, out double t, out double d);
				if (d < off)
				{
					off = d;
					best = road.S[i] + (road.S[i + 1] - road.S[i]) * t;
				}
			}
			return best;
		}

		private static double RoadY(Network.Road road, double s)
		{
			Network.Locate(road, s, out int i, out double t);
			return road.Y[i] + (road.Y[i + 1] - road.Y[i]) * t;
		}

		/// <summary>Where the foot of the road's verge is in front of a lot at u along it, as v (0 or less).</summary>
		internal static double Foot(Lot lot, double u)
		{
			double f = (u + lot.W * 0.5 + Pad) / FrontStep;
			int k = Math.Max(0, Math.Min(lot.Foot.Length - 2, (int)Math.Floor(f)));
			double t = Math.Max(0.0, Math.Min(1.0, f - k));
			return lot.Foot[k] + (lot.Foot[k + 1] - lot.Foot[k]) * t;
		}

		/// <summary>Height of a lot's surface (from sea level) at u along it.</summary>
		internal static double Surface(Lot lot, double u)
		{
			return lot.Y + lot.Grade * Math.Max(-lot.W * 0.5 - Pad, Math.Min(lot.W * 0.5 + Pad, u));
		}

		/// <summary>The radius of a circle round a lot and its levelled ground.</summary>
		internal static double Reach(Lot lot)
		{
			return Math.Sqrt(lot.W * lot.W + lot.D * lot.D) * 0.5 + Pad;
		}

		/// <summary>(x, z) in a lot's frame: along the road from its middle, and away from the road from its front.</summary>
		internal static void Local(Lot lot, double x, double z, out double u, out double v)
		{
			double rx = x - lot.X, rz = z - lot.Z;
			u = rx * lot.Dx + rz * lot.Dz;
			v = rx * -lot.Dz + rz * lot.Dx + lot.D * 0.5;
		}

		/// <summary>World x, z of the point u along and v back from the front of a lot.</summary>
		internal static void World(Lot lot, double u, double v, out double x, out double z)
		{
			x = lot.X + lot.Dx * u - lot.Dz * (v - lot.D * 0.5);
			z = lot.Z + lot.Dz * u + lot.Dx * (v - lot.D * 0.5);
		}

		/// <summary>The lot whose surface (x, z) is on, if any, and whether it is under the lot's building.</summary>
		internal static Lot At(double x, double z, out bool building)
		{
			building = false;
			List<Lot> near = Near(x, z);
			if (near == null)
			{
				return null;
			}
			foreach (Lot lot in near)
			{
				Local(lot, x, z, out double u, out double v);
				if (Math.Abs(u) <= lot.W * 0.5 && v >= Foot(lot, u) && v <= lot.D)
				{
					building = InBuilding(lot, u, v);
					return lot;
				}
			}
			return null;
		}

		/// <summary>
		/// Whether (x, z) is on a lot or within <paramref name="margin"/> of one (its levelled pad counts): nothing else is built there and
		/// no trees or grass grow there.
		/// </summary>
		internal static bool Taken(double x, double z, double margin)
		{
			List<Lot> near = Near(x, z);
			if (near == null)
			{
				return false;
			}
			foreach (Lot lot in near)
			{
				Local(lot, x, z, out double u, out double v);
				if (Math.Abs(u) <= lot.W * 0.5 + Pad + margin && v >= Foot(lot, u) - margin && v <= lot.D + Pad + margin)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Whether (x, z) is in front of a lot, between its front and the far side of its road (<paramref name="reach"/> out from its front),
		/// within <paramref name="margin"/> of its sides along the road: the way in and out of the lot, where nothing parks at the kerb.
		/// </summary>
		internal static bool Fronting(double x, double z, double reach, double margin)
		{
			List<Lot> near = Near(x, z);
			if (near == null)
			{
				return false;
			}
			foreach (Lot lot in near)
			{
				Local(lot, x, z, out double u, out double v);
				if (Math.Abs(u) <= lot.W * 0.5 + margin && v <= 0.5 && v >= -reach)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// The ground at (x, z) given the ground from the roads (<paramref name="ground"/>, from sea level): levelled just under a lot's
		/// surface over the lot and its pad, blending back over a bank about 1 in 1.6 round its sides and back, and over the verge to the
		/// road in front.
		/// </summary>
		internal static double Ground(double x, double z, double ground)
		{
			List<Lot> near = Near(x, z);
			if (near == null)
			{
				return ground;
			}
			foreach (Lot lot in near)
			{
				Local(lot, x, z, out double u, out double v);
				double du = Math.Max(0.0, Math.Abs(u) - lot.W * 0.5 - Pad);
				double y = Surface(lot, u) - Bed;
				if (v < 0.0)
				{
					// In front, out to the road's edge: the lot's surface reaches forward to the verge's foot, and the verge comes down
					// from the road's edge to the ground there, so this ground is never seen; levelled, the ground's triangles along the
					// lot's front are all at its level. The lot is under the road's surface, so the verge still falls to it. The ground
					// under the paving stays the road's, and the levelled ground never rises more than 0.4 over the road's bed (0.5
					// under its surface), so it stays under the road's edge where a mouth tilts it.
					if (du > 0.0 || v <= Foot(lot, u) - Network.Verge)
					{
						continue;
					}
					return Math.Min(y, ground + 0.4);
				}
				double dv = Math.Max(0.0, v - lot.D - Pad);
				if (du == 0.0 && dv == 0.0)
				{
					return y;
				}
				double e = Math.Sqrt(du * du + dv * dv);
				double bank = Math.Max(10.0, Math.Abs(ground - y) * 1.6 + 6.0);
				if (e < bank)
				{
					return y + (ground - y) * Noise.Step(0.0, bank, e);
				}
			}
			return ground;
		}

		// ---- index -------------------------------------------------------------------------------------------------

		private const double IndexCell = 500.0;
		private const int IndexN = 68;
		private static List<Lot>[] index;

		/// <summary>The lots whose levelled ground and its bank may reach (x, z).</summary>
		private static List<Lot> Near(double x, double z)
		{
			List<Lot>[] cells = index;
			if (cells == null)
			{
				return null;
			}
			int i = (int)Math.Floor((x + IndexN * IndexCell / 2.0) / IndexCell);
			int j = (int)Math.Floor((z + IndexN * IndexCell / 2.0) / IndexCell);
			return i < 0 || j < 0 || i >= IndexN || j >= IndexN ? null : cells[j * IndexN + i];
		}

		private static void Index()
		{
			List<Lot>[] cells = new List<Lot>[IndexN * IndexN];
			foreach (Lot lot in Lots)
			{
				// The bank is at most about 1.6 times the rough allowance plus 6.
				double reach = Reach(lot) + 30.0;
				int i0 = Math.Max(0, (int)Math.Floor((lot.X - reach + IndexN * IndexCell / 2.0) / IndexCell));
				int i1 = Math.Min(IndexN - 1, (int)Math.Floor((lot.X + reach + IndexN * IndexCell / 2.0) / IndexCell));
				int j0 = Math.Max(0, (int)Math.Floor((lot.Z - reach + IndexN * IndexCell / 2.0) / IndexCell));
				int j1 = Math.Min(IndexN - 1, (int)Math.Floor((lot.Z + reach + IndexN * IndexCell / 2.0) / IndexCell));
				for (int j = j0; j <= j1; j++)
				{
					for (int i = i0; i <= i1; i++)
					{
						(cells[j * IndexN + i] ??= new List<Lot>()).Add(lot);
					}
				}
			}
			index = cells;
		}

		private static ulong Hash(int r, long k, int side)
		{
			return Noise.Mix(Salt ^ (ulong)r * 0x9E3779B97F4A7C15UL ^ (ulong)k * 0xBF58476D1CE4E5B9UL ^ (ulong)(side + 2));
		}

		/// <summary>A number from 0 to 1 from hash <paramref name="h"/>, the <paramref name="k"/>th of several.</summary>
		internal static double Unit(ulong h, int k)
		{
			return (Noise.Mix(h + (ulong)k) >> 11) * (1.0 / 9007199254740992.0);
		}
	}
}
