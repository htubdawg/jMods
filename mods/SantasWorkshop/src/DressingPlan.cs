using System;
using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>Scenery pieces the dresser places, mapped to the Village and Arctic kits by the scene code.</summary>
	internal enum Scenery
	{
		BakeryFacade, ToyShopFacade, PostOfficeFacade, GingerbreadCottage, MintCottage, PlumCottage, NorthPole, CandyCane,
		MintCandyCane, SnowyFir, ChristmasTree, SquareChristmasTree, RedPresent, TealPresent, BluePresent, PlumPresent,
		PresentPallet, VillageLantern, MarketStall, FenceSection, SantasWorkshop, IceShelf, IceSpires, Snowbank, RailSection,
		NorthPolePlatform, StreetLamp,
	}

	internal readonly struct Placement
	{
		internal readonly Scenery Piece;
		internal readonly float X, Z, Yaw, Scale;
		/// <summary>Gets a collider. Small presents stay soft so a nudge can't wreck a car.</summary>
		internal readonly bool Solid;

		internal Placement(Scenery piece, float x, float z, float yaw, bool solid, float scale = 1f)
		{
			Piece = piece;
			X = x;
			Z = z;
			Yaw = yaw;
			Solid = solid;
			Scale = scale;
		}
	}

	/// <summary>
	/// Set dressing for every loop and road (owner, 2026-12-04: mostly facades along the sides of the track). Each zone has its
	/// own look: ice and firs in the Arctic, shopfronts and stalls round the Pole, the factory front and lamps on the Toy Works
	/// road, and a station at the exit. The joined shop rows on Village Streets and Frozen Lake are built by VillageFacade.
	/// Every piece is fitted against every road, the grid, the gift stacks and the factory hall, so nothing stands on the asphalt.
	/// Unity-free and fixed, so the route check can verify it and plot it.
	/// </summary>
	internal static class DressingPlan
	{
		internal const float NorthPoleX = 3900f, NorthPoleZ = 40f;
		private const float RoadHalfWidth = 22f;
		private const float Cell = 64f;
		/// <summary>Half width kept clear along the rail: the train is about 3.2 m wide.</summary>
		internal const float RailCorridor = 9f;

		// Footprints in game units, in the game's axes (the exporter negates the glTF X): x min, x max, z min, z max.
		// The front of every piece is +Z.
		private static readonly (float X0, float X1, float Z0, float Z1)[] Footprints =
		{
			(-15.2f, 15.2f, -4.0f, 5.9f), (-13.5f, 13.5f, -3.3f, 4.3f), (-16.5f, 16.5f, -4.0f, 4.6f),
			(-10.9f, 10.9f, -9.2f, 9.6f), (-12.5f, 12.5f, -8.9f, 9.2f), (-9.6f, 9.6f, -9.9f, 10.2f),
			(-8.6f, 8.6f, -8.6f, 8.6f), (-3.3f, 0.3f, -0.4f, 0.4f), (-5.0f, 0.7f, -0.7f, 0.7f),
			(-5.0f, 5.0f, -4.3f, 4.3f), (-5.9f, 5.9f, -5.6f, 5.6f), (-9.9f, 9.9f, -9.2f, 9.2f),
			(-2.0f, 2.0f, -2.0f, 2.0f), (-1.7f, 1.7f, -2.0f, 2.0f), (-3.0f, 3.0f, -2.3f, 2.3f), (-1.3f, 1.3f, -1.3f, 1.3f),
			(-5.0f, 5.0f, -3.6f, 3.6f), (-1.7f, 1.7f, -1.7f, 1.7f), (-6.3f, 6.3f, -4.3f, 4.3f), (-7.3f, 7.3f, -0.7f, 0.7f),
			(-52.8f, 67.0f, -11.9f, 14.9f), (-10.2f, 9.2f, -6.3f, 7.6f), (-5.0f, 4.6f, -4.0f, 3.0f), (-6.3f, 8.3f, -15.8f, 15.8f),
			(-4.0f, 4.0f, -10.2f, 11.2f), (-10.6f, 9.9f, -29.7f, 29.7f), (-1.25f, 0.95f, -1.3f, 1.3f),
		};

		private sealed class Row
		{
			internal int Leg;
			internal float To = float.PositiveInfinity;
			internal int Side;
			internal Scenery[] Palette;
			internal float GapMin, GapMax, SetbackMin, SetbackMax;
			internal float Jitter;
			// Natural pieces (ice, firs, snowbanks) vary in size; buildings stay at real scale.
			internal float ScaleMax = 1f;
		}

		private static readonly Scenery[] Ice = { Scenery.IceShelf, Scenery.IceSpires, Scenery.Snowbank, Scenery.SnowyFir, Scenery.IceSpires };
		private static readonly Scenery[] Firs = { Scenery.SnowyFir, Scenery.SnowyFir, Scenery.ChristmasTree, Scenery.Snowbank };
		private static readonly Scenery[] Shops =
		{
			Scenery.BakeryFacade, Scenery.MarketStall, Scenery.ToyShopFacade, Scenery.VillageLantern, Scenery.PostOfficeFacade,
			Scenery.ChristmasTree, Scenery.ToyShopFacade, Scenery.CandyCane, Scenery.BakeryFacade, Scenery.PostOfficeFacade,
		};
		private static readonly Scenery[] ToyWorks =
		{
			Scenery.VillageLantern, Scenery.CandyCane, Scenery.VillageLantern, Scenery.PresentPallet, Scenery.VillageLantern,
			Scenery.MintCandyCane, Scenery.VillageLantern, Scenery.SnowyFir,
		};

		private static List<Placement> placements;
		private static List<(int Leg, float Local, float X, float Z)>[,] roadCells;
		private static float originX, originZ;
		private static readonly List<(float Cx, float Cz, float Yaw, float X0, float X1, float Z0, float Z1)> boxes =
			new List<(float, float, float, float, float, float, float)>();

		internal static IReadOnlyList<Placement> Placements => placements ??= Build();

		internal static (float X0, float X1, float Z0, float Z1) Footprint(Scenery piece) => Footprints[(int)piece];

		private static List<Placement> Build()
		{
			var result = new List<Placement>();
			boxes.Clear();
			IndexRoads();
			Specials(result);
			foreach (Row row in Rows())
			{
				Dress(row, result);
			}
			Lamps(CourseLayout.PoleLoop, result);
			Scatter(result);
			return result;
		}

		private static IEnumerable<Row> Rows()
		{
			const int Left = -1, Right = 1;
			foreach (int side in new[] { Left, Right })
			{
				yield return new Row { Leg = CourseLayout.ArcticLoop, Side = side, Palette = Ice, GapMin = 6f, GapMax = 40f, SetbackMin = 8f, SetbackMax = 30f, Jitter = 45f, ScaleMax = 3f };
				yield return new Row { Leg = CourseLayout.ArcticToPole, Side = side, Palette = Ice, GapMin = 12f, GapMax = 60f, SetbackMin = 10f, SetbackMax = 40f, Jitter = 60f, ScaleMax = 3f };
				yield return new Row { Leg = CourseLayout.PoleLoop, Side = side, Palette = Shops, GapMin = 3f, GapMax = 10f, SetbackMin = 6f, SetbackMax = 9f };
				yield return new Row { Leg = CourseLayout.PoleToVillage, Side = side, Palette = ToyWorks, GapMin = 22f, GapMax = 40f, SetbackMin = 4f, SetbackMax = 7f };
				yield return new Row { Leg = CourseLayout.VillageToLake, Side = side, Palette = ToyWorks, GapMin = 26f, GapMax = 34f, SetbackMin = 4f, SetbackMax = 5f };
				yield return new Row { Leg = CourseLayout.Exit, To = CourseLayout.FinishLocal - 120f, Side = side, Palette = Ice, GapMin = 12f, GapMax = 60f, SetbackMin = 10f, SetbackMax = 40f, Jitter = 60f, ScaleMax = 3f };
			}
		}

		/// <summary>Landmarks placed by hand: the Pole plaza, the Village square, the factory front and the station.</summary>
		private static void Specials(List<Placement> result)
		{
			// The Pole and a market tree stand in the plaza wedges either side of the crossing.
			TryPlace(result, Scenery.NorthPole, NorthPoleX, NorthPoleZ, 180f, true, 8f);
			TryPlace(result, Scenery.CandyCane, 3870f, 10f, 180f, true, 4f);
			TryPlace(result, Scenery.MintCandyCane, 3934f, 10f, 0f, true, 4f);
			TryPlace(result, Scenery.SquareChristmasTree, 3900f, -360f, 0f, true, 8f);
			TryPlace(result, Scenery.RedPresent, 3884f, -330f, 20f, false, 4f);
			TryPlace(result, Scenery.BluePresent, 3918f, -334f, -15f, false, 4f);
			TryPlace(result, Scenery.TealPresent, 3900f, -326f, 40f, false, 4f);

			// The Village square: a tall tree ringed by stalls, inside the blocks.
			TryPlace(result, Scenery.SquareChristmasTree, 6300f, 1000f, 0f, true, 8f);
			for (int i = 0; i < 6; i++)
			{
				float angle = i * 60f + 30f;
				float radians = angle * (float)Math.PI / 180f;
				float x = 6300f + 52f * (float)Math.Sin(radians), z = 1000f + 52f * (float)Math.Cos(radians);
				TryPlace(result, Scenery.MarketStall, x, z, angle + 180f, true, 8f);
				TryPlace(result, i % 2 == 0 ? Scenery.PlumPresent : Scenery.RedPresent, 6300f + 22f * (float)Math.Sin(radians + 0.5f),
					1000f + 22f * (float)Math.Cos(radians + 0.5f), angle, false, 4f);
			}

			// The factory front spans the Toy Works road just before the hall, its opening over the asphalt.
			CourseLeg toy = CourseLayout.Legs[CourseLayout.VillageToLake];
			var (fx, fz, dx, dz) = Frame(toy, CourseLayout.HallLocal - 62f);
			float facing = Yaw(-dx, -dz);
			result.Add(new Placement(Scenery.SantasWorkshop, fx, fz, facing, true));
			Reserve(fx, fz, facing, Footprints[(int)Scenery.SantasWorkshop]);

			// The North Pole railway beside the exit straight, with the platform just past the finish. The rail runs on east
			// out of sight, where the finale's train starts, and keeps a clear corridor so nothing stands in the train's way.
			float railZ = FinaleTimeline.RailZ;
			for (float x = FinaleTimeline.RailWestX; x <= FinaleTimeline.RailEastX; x += 19.8f)
			{
				result.Add(new Placement(Scenery.RailSection, x, railZ, 90f, false));
			}
			TryPlace(result, Scenery.NorthPolePlatform, FinaleTimeline.PlatformX, FinaleTimeline.PlatformZ, -90f, true, 6f);
			float half = (FinaleTimeline.RailEastX - FinaleTimeline.RailWestX) * 0.5f + 30f;
			Reserve((FinaleTimeline.RailEastX + FinaleTimeline.RailWestX) * 0.5f, railZ, 0f, (-half, half, -RailCorridor, RailCorridor));

			// Candy canes at the Frozen Lake hairpin, on the outside of the turn.
			TryPlace(result, Scenery.MintCandyCane, 11300f, 1060f, 0f, true, 6f);
			TryPlace(result, Scenery.CandyCane, 11260f, 1050f, 30f, true, 6f);
			TryPlace(result, Scenery.CandyCane, 11340f, 1050f, -30f, true, 6f);
		}

		private static void Dress(Row row, List<Placement> result)
		{
			CourseLeg leg = CourseLayout.Legs[row.Leg];
			float end = Math.Min(row.To, leg.Length);
			float along = 20f;
			int index = 0;
			while (along < end - 20f)
			{
				uint seed = Hash(row.Leg, row.Side, index);
				Scenery piece = row.Palette[(int)(seed % (uint)row.Palette.Length)];
				float scale = Natural(piece) ? Lerp(1f, row.ScaleMax, Unit(seed >> 20)) : 1f;
				var box = Scaled(Footprints[(int)piece], scale);
				float width = box.X1 - box.X0;
				float center = along + width * 0.5f;
				float setback = Lerp(row.SetbackMin, row.SetbackMax, Unit(seed >> 8));
				float depth = row.Jitter * Unit(seed >> 16);
				var (x, z, dx, dz) = Frame(leg, center);
				// Right of the direction of travel is (dz, -dx).
				float rx = dz * row.Side, rz = -dx * row.Side;
				float boundary = CourseWallPlan.Encloses(row.Leg, center) ? CourseWallPlan.SceneryClearance : RoadHalfWidth;
				float offset = boundary + setback + depth + box.Z1;
				float px = x + rx * offset, pz = z + rz * offset;
				float yaw = Yaw(-rx, -rz) + (row.Jitter > 0f ? (Unit(seed >> 4) - 0.5f) * 90f : 0f);
				TryPlace(result, piece, px, pz, yaw, piece is not (Scenery.RedPresent or Scenery.TealPresent or Scenery.BluePresent or Scenery.PlumPresent), row.SetbackMin, scale);
				along += width + Lerp(row.GapMin, row.GapMax, Unit(seed >> 12));
				index++;
			}
		}

		/// <summary>Spacing of the decorated street lamps along a kerb; they alternate sides every half spacing.</summary>
		internal const float LampSpacing = 66f;
		/// <summary>The lamp's foot from the road edge: a narrow pad between the asphalt and the shopfronts.</summary>
		internal const float LampSetback = 4.9f;

		/// <summary>
		/// Open World's decorated street lamps down the North Pole kerbs, on alternating sides, after the shopfronts so
		/// they only fill the pads in front of them. Each lamp's front points left of the direction of travel, so its wreath (on
		/// the lamp's own left) faces the oncoming cars on either kerb. Junctions and tight inside bends drop out on clearance.
		/// </summary>
		private static void Lamps(int legIndex, List<Placement> result)
		{
			CourseLeg leg = CourseLayout.Legs[legIndex];
			int index = 0;
			for (float along = LampSpacing * 0.5f; along < leg.Length - 10f; along += LampSpacing * 0.5f, index++)
			{
				int side = index % 2 == 0 ? 1 : -1;
				var (x, z, dx, dz) = Frame(leg, along);
				float offset = RoadHalfWidth + LampSetback;
				float px = x + dz * side * offset, pz = z - dx * side * offset;
				TryPlace(result, Scenery.StreetLamp, px, pz, Yaw(-dz, dx), true, 3.5f, 1f, 0.3f);
			}
		}

		/// <summary>Firs and ice fill the snow between the roads, thinning out with distance.</summary>
		private static void Scatter(List<Placement> result)
		{
			const float Spacing = 80f;
			for (float gx = -900f; gx < CourseLayout.FinishX + 900f; gx += Spacing)
			{
				for (float gz = -1500f; gz < 2400f; gz += Spacing)
				{
					uint seed = Hash((int)(gx / Spacing) + 5000, (int)(gz / Spacing) + 5000, 77);
					float x = gx + (Unit(seed) - 0.5f) * Spacing * 0.8f;
					float z = gz + (Unit(seed >> 8) - 0.5f) * Spacing * 0.8f;
					var (leg, gap) = NearestRoad(x, z, 320f);
					if (leg < 0 || gap < 70f || Unit(seed >> 16) > 1.15f - gap / 320f || LakeScenery.Inside(x, z))
					{
						continue;
					}
					Scenery[] palette = leg is CourseLayout.Start or CourseLayout.ArcticLoop or CourseLayout.ArcticToPole or CourseLayout.Exit or CourseLayout.LakeLoop
						? Ice : Firs;
					Scenery piece = palette[(int)((seed >> 4) % (uint)palette.Length)];
					float scale = Lerp(1.2f, palette == Ice ? 3.4f : 1.9f, Unit(seed >> 24));
					TryPlace(result, piece, x, z, Unit(seed >> 20) * 360f, true, 40f, scale);
				}
			}
		}

		private static bool Natural(Scenery piece) =>
			piece is Scenery.IceShelf or Scenery.IceSpires or Scenery.Snowbank or Scenery.SnowyFir;

		private static (float X0, float X1, float Z0, float Z1) Scaled((float X0, float X1, float Z0, float Z1) box, float scale) =>
			(box.X0 * scale, box.X1 * scale, box.Z0 * scale, box.Z1 * scale);

		private static bool TryPlace(List<Placement> result, Scenery piece, float x, float z, float yaw, bool solid, float clearance,
			float scale = 1f, float pad = 1.5f)
		{
			var box = Scaled(Footprints[(int)piece], scale);
			if (Excluded(x, z) || !ClearOfRoads(x, z, yaw, box, clearance) || Overlaps(x, z, yaw, box, pad))
			{
				return false;
			}
			result.Add(new Placement(piece, x, z, yaw, solid, scale));
			Reserve(x, z, yaw, box);
			return true;
		}

		private static void Reserve(float x, float z, float yaw, (float X0, float X1, float Z0, float Z1) box) =>
			boxes.Add((x, z, yaw, box.X0, box.X1, box.Z0, box.Z1));

		/// <summary>The grid and lights, the gift stacks and the factory hall keep their space.</summary>
		private static bool Excluded(float x, float z)
		{
			if (x > -340f && x < 140f && z > CourseLayout.StartZ - 110f && z < CourseLayout.StartZ + 110f)
			{
				return true;
			}
			foreach (var (leg, local, side) in CourseLayout.GiftStacks)
			{
				var (sx, sz, dx, dz) = Frame(CourseLayout.Legs[leg], local);
				float offset = RoadHalfWidth + 3f;
				sx += dz * side * offset;
				sz -= dx * side * offset;
				if ((x - sx) * (x - sx) + (z - sz) * (z - sz) < 55f * 55f)
				{
					return true;
				}
			}
			var (hx, hz, hdx, hdz) = Frame(CourseLayout.Legs[CourseLayout.VillageToLake], CourseLayout.HallLocal);
			float along = (x - hx) * hdx + (z - hz) * hdz;
			float across = (x - hx) * hdz - (z - hz) * hdx;
			return along > -100f && along < 420f && Math.Abs(across) < 140f;
		}

		private static bool ClearOfRoads(float x, float z, float yaw, (float X0, float X1, float Z0, float Z1) box, float clearance)
		{
			float reach = RoadHalfWidth + clearance;
			float radius = (float)Math.Sqrt(Math.Max(box.X0 * box.X0, box.X1 * box.X1) + Math.Max(box.Z0 * box.Z0, box.Z1 * box.Z1)) + Math.Max(reach, CourseWallPlan.SceneryClearance);
			float s = (float)Math.Sin(yaw * Math.PI / 180.0), c = (float)Math.Cos(yaw * Math.PI / 180.0);
			int cx0 = CellX(x - radius), cx1 = CellX(x + radius), cz0 = CellZ(z - radius), cz1 = CellZ(z + radius);
			for (int i = Math.Max(cx0, 0); i <= Math.Min(cx1, roadCells.GetLength(0) - 1); i++)
			{
				for (int j = Math.Max(cz0, 0); j <= Math.Min(cz1, roadCells.GetLength(1) - 1); j++)
				{
					var cell = roadCells[i, j];
					if (cell == null)
					{
						continue;
					}
					foreach (var (leg, local, px, pz) in cell)
					{
						float dx = px - x, dz = pz - z;
						// Into the piece's own axes: the inverse of a yaw about +Y.
						float lx = dx * c - dz * s, lz = dx * s + dz * c;
						float ox = Math.Max(Math.Max(box.X0 - lx, lx - box.X1), 0f);
						float oz = Math.Max(Math.Max(box.Z0 - lz, lz - box.Z1), 0f);
						float boundary = CourseWallPlan.Encloses(leg, local) ? Math.Max(reach, CourseWallPlan.SceneryClearance) : reach;
						if (ox * ox + oz * oz < boundary * boundary)
						{
							return false;
						}
					}
				}
			}
			return true;
		}

		/// <summary>Separating-axis test against every piece already placed, with a little elbow room (less for a slim lamp post).</summary>
		private static bool Overlaps(float x, float z, float yaw, (float X0, float X1, float Z0, float Z1) box, float pad)
		{
			var a = Corners(x, z, yaw, box, pad);
			foreach (var other in boxes)
			{
				float reachA = Radius(box), reachB = Radius((other.X0, other.X1, other.Z0, other.Z1));
				float ddx = other.Cx - x, ddz = other.Cz - z;
				if (ddx * ddx + ddz * ddz > (reachA + reachB + 4f) * (reachA + reachB + 4f))
				{
					continue;
				}
				var b = Corners(other.Cx, other.Cz, other.Yaw, (other.X0, other.X1, other.Z0, other.Z1), 1.5f);
				if (!Separated(a, b) && !Separated(b, a))
				{
					return true;
				}
			}
			return false;
		}

		private static float Radius((float X0, float X1, float Z0, float Z1) box) =>
			(float)Math.Sqrt(Math.Max(box.X0 * box.X0, box.X1 * box.X1) + Math.Max(box.Z0 * box.Z0, box.Z1 * box.Z1));

		private static (float X, float Z)[] Corners(float x, float z, float yaw, (float X0, float X1, float Z0, float Z1) box, float pad)
		{
			float s = (float)Math.Sin(yaw * Math.PI / 180.0), c = (float)Math.Cos(yaw * Math.PI / 180.0);
			var corners = new (float X, float Z)[4];
			float[] xs = { box.X0 - pad, box.X1 + pad, box.X1 + pad, box.X0 - pad };
			float[] zs = { box.Z0 - pad, box.Z0 - pad, box.Z1 + pad, box.Z1 + pad };
			for (int i = 0; i < 4; i++)
			{
				// A yaw about +Y takes local (1, 0, 0) to (c, 0, -s) and (0, 0, 1) to (s, 0, c).
				corners[i] = (x + xs[i] * c + zs[i] * s, z - xs[i] * s + zs[i] * c);
			}
			return corners;
		}

		private static bool Separated((float X, float Z)[] a, (float X, float Z)[] b)
		{
			for (int i = 0; i < 4; i++)
			{
				var p = a[i];
				var q = a[(i + 1) % 4];
				float nx = q.Z - p.Z, nz = p.X - q.X;
				float minA = float.PositiveInfinity, maxA = float.NegativeInfinity, minB = float.PositiveInfinity, maxB = float.NegativeInfinity;
				foreach (var v in a)
				{
					float d = v.X * nx + v.Z * nz;
					minA = Math.Min(minA, d);
					maxA = Math.Max(maxA, d);
				}
				foreach (var v in b)
				{
					float d = v.X * nx + v.Z * nz;
					minB = Math.Min(minB, d);
					maxB = Math.Max(maxB, d);
				}
				if (maxA < minB || maxB < minA)
				{
					return true;
				}
			}
			return false;
		}

		private static void IndexRoads()
		{
			float minX = float.PositiveInfinity, minZ = float.PositiveInfinity, maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
			foreach (CourseLeg leg in CourseLayout.Legs)
			{
				for (int i = 0; i < leg.X.Length; i++)
				{
					minX = Math.Min(minX, leg.X[i]);
					maxX = Math.Max(maxX, leg.X[i]);
					minZ = Math.Min(minZ, leg.Z[i]);
					maxZ = Math.Max(maxZ, leg.Z[i]);
				}
			}
			originX = minX - 4f * Cell;
			originZ = minZ - 4f * Cell;
			roadCells = new List<(int, float, float, float)>[(int)((maxX - originX) / Cell) + 6, (int)((maxZ - originZ) / Cell) + 6];
			for (int l = 0; l < CourseLayout.Legs.Length; l++)
			{
				CourseLeg leg = CourseLayout.Legs[l];
				for (int i = 0; i < leg.X.Length; i++)
				{
					int cx = CellX(leg.X[i]), cz = CellZ(leg.Z[i]);
					(roadCells[cx, cz] ??= new List<(int, float, float, float)>()).Add((l, leg.Arc[i], leg.X[i], leg.Z[i]));
				}
			}
		}

		private static (int Leg, float Distance) NearestRoad(float x, float z, float within)
		{
			int best = -1;
			float bestSquared = within * within;
			for (int i = Math.Max(CellX(x - within), 0); i <= Math.Min(CellX(x + within), roadCells.GetLength(0) - 1); i++)
			{
				for (int j = Math.Max(CellZ(z - within), 0); j <= Math.Min(CellZ(z + within), roadCells.GetLength(1) - 1); j++)
				{
					var cell = roadCells[i, j];
					if (cell == null)
					{
						continue;
					}
					foreach (var (leg, _, px, pz) in cell)
					{
						float d = (px - x) * (px - x) + (pz - z) * (pz - z);
						if (d < bestSquared)
						{
							bestSquared = d;
							best = leg;
						}
					}
				}
			}
			return (best, (float)Math.Sqrt(bestSquared));
		}

		private static int CellX(float x) => (int)Math.Floor((x - originX) / Cell);
		private static int CellZ(float z) => (int)Math.Floor((z - originZ) / Cell);

		/// <summary>Point and unit direction on a leg.</summary>
		private static (float X, float Z, float Dx, float Dz) Frame(CourseLeg leg, float local)
		{
			var (x, z) = leg.Point(local);
			var (ax, az) = leg.Point(local - 3f);
			var (bx, bz) = leg.Point(local + 3f);
			float dx = bx - ax, dz = bz - az;
			float length = (float)Math.Sqrt(dx * dx + dz * dz);
			return (x, z, dx / length, dz / length);
		}

		/// <summary>The yaw in degrees that turns a piece's front (+Z) toward a direction.</summary>
		private static float Yaw(float dx, float dz) => (float)(Math.Atan2(dx, dz) * 180.0 / Math.PI);

		private static float Lerp(float a, float b, float t) => a + (b - a) * t;

		private static float Unit(uint bits) => (bits & 0xFFFF) / 65536f;

		private static uint Hash(int a, int b, int c)
		{
			unchecked
			{
				uint h = (uint)a * 0x9E3779B1u ^ (uint)b * 0x85EBCA77u ^ (uint)c * 0xC2B2AE3Du;
				h ^= h >> 15;
				h *= 0x2C1B3C6Du;
				h ^= h >> 12;
				h *= 0x297A2D39u;
				h ^= h >> 15;
				return h;
			}
		}
	}
}
