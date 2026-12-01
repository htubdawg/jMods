using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// Buildings, made in code in the game's low-poly pixel style: houses along the roads of every town and village, high-street shops
	/// with flats over them on the main roads through their middles, a cluster of glass towers in the main town's centre, a church in
	/// every village, a farmhouse, a barn and a shed at every farm, and the retail park and businesses on their lots (<see cref="Town"/>)
	/// with the car parks, yards and forecourts in front of them. Worked out per tile on a worker thread, all of a tile's buildings in one
	/// mesh (a submesh per material) with one collider.
	///
	/// Houses stand on plots along each road, one every so far along it (counted from the road's start, so every plot is decided once,
	/// by the tile its road piece is in, and the same on every machine): terraced, taller and close to the road in a town's middle,
	/// detached and set back further out and in villages. A plot is only built on if the house fits: every corner nearer its own road
	/// than any other (each road gets its own side of every block, so houses on different streets never overlap), off every road and
	/// lot, out of the water, and on ground that does not fall more than 6 across it.
	/// </summary>
	internal static class Buildings
	{
		/// <summary>
		/// Materials, in submesh order: five walls, three pitched roofs, a flat roof; glass curtain wall, shopfronts, metal cladding,
		/// signs, a filling station's canopy; the lots' asphalt, parking bays and concrete; the circuit's garage doors and stand seats;
		/// the rally stage's gravel yard, straw bales and arch banners; the road signs' boards and posts (their lettering atlas); then
		/// three more walls (yellow stock brick, sage and rose render), two more roofs (brown pantiles, thatch) and the painted trim
		/// (fascias, barge boards, soffits, copings); then Shoopz's red and its sign. The new ones go on the end so the old indices keep their
		/// meaning.
		/// </summary>
		internal const int Brick = 0, Render = 1, White = 2, Stone = 3, Wood = 4, RedTile = 5, Slate = 6, Metal = 7, Flat = 8;
		internal const int Glass = 9, Shopfront = 10, Cladding = 11, Sign = 12, Canopy = 13, Asphalt = 14, Bays = 15, Concrete = 16, GarageDoor = 17, Seats = 18;
		internal const int Gravel = 19, Straw = 20, Banner = 21, Board = 22;
		internal const int Stock = 23, Sage = 24, Rose = 25, BrownTile = 26, Thatch = 27, Trim = 28, ShoopzRed = 29, ShoopzSign = 30, Count = 31;

		/// <summary>No roof (a box drawn with walls only).</summary>
		private const int None = -1;

		/// <summary>
		/// The rows of a wall atlas (<see cref="WallAtlas"/>), each one bay by one storey: two kinds of window (a sash, a wider casement),
		/// a church's lancet, a front door, plain wall (gables, chimneys, parapets) and the plinth under the ground floor. A wall is drawn
		/// a storey at a time, each storey's quad reading one row, so windows always sit whole in their storey, the door in its bay.
		/// </summary>
		internal const int Sash = 0, Casement = 1, Lancet = 2, DoorRow = 3, PlainRow = 4, PlinthRow = 5, AtlasRows = 6;

		/// <summary>The wall materials drawn from an atlas a storey at a time (the rest tile one texture over the whole wall).</summary>
		internal static bool Atlas(int material)
		{
			return material == Brick || material == Render || material == White || material == Stone || material == Stock || material == Sage || material == Rose;
		}

		/// <summary>
		/// How a building looks: its walls (material and window style), how high its plinth stands before the ground floor starts and how
		/// high its walls go from there, its roof (pitched with gables, hipped, or flat; how far the gables' ends overhang; chimneys), a
		/// shop or other front on its ground floor, and the bay its front door is in.
		/// </summary>
		internal struct Look
		{
			internal int Wall, Roof, Style;
			internal float Plinth, Walls;
			internal bool Hip;
			/// <summary>How far the roof runs past the gable walls (small on a terrace, so neighbours' roofs never overlap).</summary>
			internal float EndOver;
			/// <summary>0, 1 (at the far gable) or 2 (one at each).</summary>
			internal int Chimneys;
			internal int Front, Variant;
			/// <summary>The bay of the front wall the door is in (-1: none).</summary>
			internal int Door;
			/// <summary>How high the front material goes from the base (0: the ground storey). A lot's shop is drawn so.</summary>
			internal float FrontH;
			/// <summary>Whether a flat roof on an atlas wall has a parapet round it.</summary>
			internal bool Parapet;

			internal static Look Of(int wall, int roof, float walls)
			{
				return new Look { Wall = wall, Roof = roof, Style = Sash, Walls = walls, EndOver = 0.8f, Front = -1, Variant = -1, Door = -1, Parapet = true };
			}
		}

		/// <summary>A storey's height (3 m), and a bay's width (one window).</summary>
		private const float Storey = 10f;
		private const float Bay = 8f;

		/// <summary>A parking bay's width (2.7 m) and length (4.8 m).</summary>
		private const double BayWidth = 9.0;
		private const double BayLength = 16.0;

		/// <summary>How far from the main town's middle (as a share of its radius) its towers stand.</summary>
		private const double TowerReach = HalfGripOpenWorld.Plots.TowerReach;

		internal sealed class Data
		{
			internal RoadMeshData Mesh;
			/// <summary>World x, z and radius of every building, so trees and grass keep off them.</summary>
			internal List<(double x, double z, double r)> Footprints = new List<(double, double, double)>();
			/// <summary>The houses', wings', towers' and churches' footprints as drawn: middle, along (dx, dz), width along and depth across. For meshcheck (clear of the roads).</summary>
			internal List<(double x, double z, double dx, double dz, double w, double d)> Boxes = new List<(double, double, double, double, double, double)>();
		}

		private static readonly ulong Salt = Noise.Mix(WorldGen.Seed + 601);

		internal static Data Build(int tx, int tz, float tileSize)
		{
			Data data = new Data();
			Builder b = new Builder(tx * (double)tileSize, tz * (double)tileSize);
			List<long> pieces = Network.PiecesIn(tx, tz, tileSize);
			if (pieces != null)
			{
				foreach (long piece in pieces)
				{
					int r = (int)(piece >> 32);
					Network.Road road = Network.Roads[r];
					if (road.Kind == RoadKind.Trunk || Network.Unpaved(road.Kind))
					{
						continue;
					}
					Plots(b, data, r, road, (int)(uint)piece);
				}
			}
			foreach (Places.Place p in Places.All)
			{
				if (Math.Floor(p.X / tileSize) != tx || Math.Floor(p.Z / tileSize) != tz)
				{
					continue;
				}
				if (p.Kind == PlaceKind.Hamlet)
				{
					Farm(b, data, p);
				}
				else if (p.Kind == PlaceKind.Village)
				{
					Church(b, data, p);
				}
			}
			foreach (Network.Home home in Network.Homes)
			{
				if (home.House && Math.Floor(home.X / tileSize) == tx && Math.Floor(home.Z / tileSize) == tz)
				{
					Cottage(b, data, home);
				}
				if (Math.Floor(home.MailX / tileSize) == tx && Math.Floor(home.MailZ / tileSize) == tz)
				{
					Mailbox(b, data, home);
				}
			}
			foreach (Parks.Bench bench in Parks.Benches)
			{
				if (Math.Floor(bench.X / tileSize) == tx && Math.Floor(bench.Z / tileSize) == tz)
				{
					Bench(b, data, bench);
				}
			}
			// Each lot is built whole by the tile its middle is in.
			foreach (Town.Lot lot in Town.Lots)
			{
				if (Math.Floor(lot.X / tileSize) == tx && Math.Floor(lot.Z / tileSize) == tz)
				{
					Lot(b, data, lot);
				}
			}
			CircuitParts(b, data, tx, tz, tileSize);
			RallyParts(b, data, tx, tz, tileSize);
			ClimbParts(b, data, tx, tz, tileSize);
			SignParts(b, data, tx, tz, tileSize);
			data.Mesh = b.Done();
			return data;
		}

		// ---- the circuit -------------------------------------------------------------------------------------------

		/// <summary>
		/// The circuit's barrier, pit wall, garages, grandstands and start gantry (<see cref="Circuit"/>), each built by the tile its start
		/// or middle is in. All stand on the levelled ground, a plane tilted at most 2%: each is set into it as far as it falls across.
		/// </summary>
		private static void CircuitParts(Builder b, Data data, int tx, int tz, float tileSize)
		{
			if (!Circuit.Exists)
			{
				return;
			}
			// The armco outside the loop, a rail along each piece of the lap (none along the pits).
			for (int i = 0; i < Circuit.Count; i++)
			{
				int q = (i + 1) % Circuit.Count;
				if (Math.Floor(Circuit.X[i] / tileSize) != tx || Math.Floor(Circuit.Z[i] / tileSize) != tz || !Circuit.BarrierAt(Circuit.S[i]))
				{
					continue;
				}
				double ax = Circuit.X[i] + Circuit.Rx[i] * Circuit.Barrier, az = Circuit.Z[i] + Circuit.Rz[i] * Circuit.Barrier;
				double bx = Circuit.X[q] + Circuit.Rx[q] * Circuit.Barrier, bz = Circuit.Z[q] + Circuit.Rz[q] * Circuit.Barrier;
				double len = Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az));
				if (len < 0.01)
				{
					continue;
				}
				CircuitSolid(b, (ax + bx) * 0.5, (az + bz) * 0.5, (bx - ax) / len, (bz - az) / len, len + 0.3, 0.5, 2.6f, Metal);
			}
			// The pit wall between the track and the pit lane, in 20-unit lengths.
			double wallV = (Circuit.PitWallIn + Circuit.PitWallOut) * 0.5;
			for (double u = Circuit.PitA; u < Circuit.PitB - 0.01; u += 20.0)
			{
				double u1 = Math.Min(Circuit.PitB, u + 20.0);
				Circuit.Straight((u + u1) * 0.5, wallV, out double x, out double z);
				if (Math.Floor(x / tileSize) == tx && Math.Floor(z / tileSize) == tz)
				{
					CircuitSolid(b, x, z, Circuit.DirX, Circuit.DirZ, u1 - u, Circuit.PitWallOut - Circuit.PitWallIn, 3.5f, Concrete);
				}
			}
			// The garages: one long building, a door for each garage on the pit lane, a glass floor of hospitality boxes over them.
			{
				double u = (Circuit.GaragesA + Circuit.GaragesB) * 0.5, v = (Circuit.PitLaneOut + Circuit.GaragesOut) * 0.5;
				Circuit.Straight(u, v, out double x, out double z);
				if (Math.Floor(x / tileSize) == tx && Math.Floor(z / tileSize) == tz)
				{
					double w = Circuit.GaragesB - Circuit.GaragesA, d = Circuit.GaragesOut - Circuit.PitLaneOut;
					Footing(x, z, -Circuit.DirX, -Circuit.DirZ, w, d, out float y, out float extra);
					// Turned to face the pit lane (a box's front faces away from its "across").
					b.Box(x, z, y, -Circuit.DirX, -Circuit.DirZ, (float)w, (float)d, 22f + extra, Cladding, Flat, GarageDoor, Storey + extra);
					// Standing out from the front wall a little (flush with it, the two faces would flicker).
					Circuit.Straight(u, Circuit.PitLaneOut - 0.2, out double gx, out double gz);
					Footing(gx, gz, -Circuit.DirX, -Circuit.DirZ, w, 1.0, out float gy, out float _);
					b.Box(gx, gz, gy + 12f, -Circuit.DirX, -Circuit.DirZ, (float)w, 1.2f, 8f, Glass, Flat, Glass, 8f);
					data.Footprints.Add((x, z, Math.Sqrt(w * w + d * d) * 0.5));
				}
			}
			// The start gantry over the start line: a post each side, a beam of lights and a sign facing the grid.
			{
				double v0 = -Circuit.Half - 4.0, v1 = Circuit.PitWallOut + 1.0;
				Circuit.Straight(Circuit.StartS, (v0 + v1) * 0.5, out double x, out double z);
				if (Math.Floor(x / tileSize) == tx && Math.Floor(z / tileSize) == tz)
				{
					foreach (double v in new[] { v0, v1 })
					{
						Circuit.Straight(Circuit.StartS, v, out double px, out double pz);
						CircuitSolid(b, px, pz, Circuit.DirX, Circuit.DirZ, 1.6, 1.6, 26f, Metal);
					}
					float y = (float)(Circuit.PlaneAt(x, z) + Network.Lift);
					// Along across the track (to its right), so its front faces back down the straight at the grid.
					b.Box(x, z, y + 20f, Circuit.DirZ, -Circuit.DirX, (float)(v1 - v0 + 2.0), 2.4f, 6f, Metal, Flat, Sign, 6f, 0);
				}
			}
			foreach (Circuit.Stand s in Circuit.Stands)
			{
				if (Math.Floor(s.X / tileSize) == tx && Math.Floor(s.Z / tileSize) == tz)
				{
					Stand(b, data, s);
				}
			}
		}

		/// <summary>
		/// A grandstand: rows of seats stepping up away from the track, a back wall, a roof over them on posts at the front. Built in
		/// its own frame: along its length (ax, az), towards the track (s.Fx, s.Fz).
		/// </summary>
		private static void Stand(Builder b, Data data, Circuit.Stand s)
		{
			const int rows = 8;
			const float rise = 3f;
			double ax = -s.Fz, az = s.Fx;
			double row = s.Depth / (rows + 1);
			Footing(s.X, s.Z, ax, az, s.Length, s.Depth, out float y, out float extra);
			for (int r = 0; r < rows; r++)
			{
				// Each row's block runs from its front edge to the back, on top of the ones in front of it.
				double from = r * row, depth = s.Depth - from;
				double cx = s.X + s.Fx * (s.Depth * 0.5 - from - depth * 0.5), cz = s.Z + s.Fz * (s.Depth * 0.5 - from - depth * 0.5);
				b.Solid(cx, cz, y, ax, az, (float)s.Length, (float)depth, extra + 2f + (r + 1) * rise, r == 0 ? Concrete : Seats);
			}
			float top = extra + 2f + rows * rise;
			double backX = s.X - s.Fx * (s.Depth * 0.5 - 0.5), backZ = s.Z - s.Fz * (s.Depth * 0.5 - 0.5);
			b.Solid(backX, backZ, y, ax, az, (float)s.Length, 1.0f, top + 10f, Cladding);
			// The roof reaches out over the front row; posts hold it at the front.
			double roofX = s.X + s.Fx * 2.0, roofZ = s.Z + s.Fz * 2.0;
			b.Solid(roofX, roofZ, y + top + 10f, ax, az, (float)s.Length + 2f, (float)s.Depth + 4f, 1.2f, Metal);
			for (double along = -s.Length * 0.5 + 2.0; along <= s.Length * 0.5 - 1.9; along += (s.Length - 4.0) / Math.Max(1.0, Math.Round(s.Length / 40.0)))
			{
				double px = s.X + ax * along + s.Fx * (s.Depth * 0.5 + 3.0), pz = s.Z + az * along + s.Fz * (s.Depth * 0.5 + 3.0);
				b.Solid(px, pz, y, ax, az, 0.8f, 0.8f, top + 10f, Metal);
			}
			data.Footprints.Add((s.X, s.Z, Math.Sqrt(s.Length * s.Length + s.Depth * s.Depth) * 0.5));
		}

		/// <summary>A box of one material standing on the circuit's levelled ground, set into it as far as the ground falls across it.</summary>
		private static void CircuitSolid(Builder b, double x, double z, double dx, double dz, double w, double d, float h, int material)
		{
			Footing(x, z, dx, dz, w, d, out float y, out float extra);
			b.Solid(x, z, y, dx, dz, (float)w, (float)d, h + extra, material);
		}

		/// <summary>
		/// Where a box w along (dx, dz) by d across, centred at (x, z), stands on the circuit's plane: its base (a scene height) at the
		/// lowest of its corners and a little under, and how much higher the highest corner is (added to its walls).
		/// </summary>
		private static void Footing(double x, double z, double dx, double dz, double w, double d, out float y, out float extra)
		{
			double low = double.MaxValue, high = double.MinValue;
			for (int a = -1; a <= 1; a += 2)
			{
				for (int c = -1; c <= 1; c += 2)
				{
					double px = x + dx * w * 0.5 * a - dz * d * 0.5 * c, pz = z + dz * w * 0.5 * a + dx * d * 0.5 * c;
					double h = Circuit.PlaneAt(px, pz);
					low = Math.Min(low, h);
					high = Math.Max(high, h);
				}
			}
			y = (float)(low + Network.Lift) - 0.3f;
			extra = (float)(high - low) + 0.3f;
		}

		// ---- road signs -------------------------------------------------------------------------------------------

		/// <summary>
		/// The road signs (<see cref="Signs"/>), each built by the tile its foot is in: posts from under the ground up, and boards with
		/// their lettering from the atlas on the front (on both faces of a finger, so it reads from either side; a name sign's back is
		/// plain), all on the ground at the sign's foot.
		/// </summary>
		private static void SignParts(Builder b, Data data, int tx, int tz, float tileSize)
		{
			foreach (Signs.Sign sign in Signs.All)
			{
				if (Math.Floor(sign.X / tileSize) != tx || Math.Floor(sign.Z / tileSize) != tz)
				{
					continue;
				}
				if (sign.Hidden)
				{
					// At a junction with lights: on the mast arms instead, its ground kept clear.
					data.Footprints.Add((sign.X, sign.Z, sign.Radius));
					continue;
				}
				float foot = (float)WorldGen.Height(sign.X, sign.Z);
				Signs.Face post = sign.Finger ? Signs.WhitePatch : Signs.GreyPatch;
				foreach (Signs.Post p in sign.Posts)
				{
					// From a little under the lowest ground round it, so it never stands on air where the verge falls away.
					float low = Math.Min(foot, (float)WorldGen.Height(p.X, p.Z)) - 0.6f;
					b.Pole(p.X, p.Z, low, (float)Signs.PostSide, foot + (float)p.Top - low, Board, Middle(post));
				}
				foreach (Signs.Board board in sign.Boards)
				{
					SignBoard(b, board, foot);
				}
				data.Footprints.Add((sign.X, sign.Z, sign.Radius));
			}
		}

		/// <summary>The middle of an atlas face, as a texture coordinate (for parts drawn in one plain colour).</summary>
		private static Vector2 Middle(Signs.Face f)
		{
			return new Vector2((f.X + f.W * 0.5f) / Signs.AtlasW, 1f - (f.Y + f.H * 0.5f) / Signs.AtlasH);
		}

		/// <summary>Texture coordinate (u, v), 0 to 1 across an atlas face from its bottom-left.</summary>
		private static Vector2 Within(Signs.Face f, float u, float v)
		{
			return new Vector2((f.X + u * f.W) / Signs.AtlasW, 1f - (f.Y + (1f - v) * f.H) / Signs.AtlasH);
		}

		/// <summary>
		/// One board: its outline (a rectangle, or a finger's pentagon pointed at its front face's left end) as a front and a back face,
		/// with the edges between them in the board's plain colour.
		/// </summary>
		private static void SignBoard(Builder b, Signs.Board board, float foot)
		{
			// Across the front face, left to right as seen from in front: the right of the way the viewer looks, (-Nx, -Nz).
			double ux = -board.Nz, uz = board.Nx;
			List<(float u, float v)> outline = board.Pointed
				? new List<(float u, float v)> { (0f, 0.5f), ((float)board.Tip, 0f), (1f, 0f), (1f, 1f), ((float)board.Tip, 1f) }
				: new List<(float u, float v)> { (0f, 0f), (1f, 0f), (1f, 1f), (0f, 1f) };
			int n = outline.Count;
			Vector3 normal = new Vector3((float)board.Nx, 0f, (float)board.Nz);
			Vector3[] front = new Vector3[n], back = new Vector3[n];
			Vector2[] fuv = new Vector2[n], buv = new Vector2[n];
			bool plainBack = board.Back.W == 0;
			for (int k = 0; k < n; k++)
			{
				(float u, float v) = outline[k];
				double x = board.X + ux * (u - 0.5) * board.W, z = board.Z + uz * (u - 0.5) * board.W;
				float y = foot + (float)(board.Lift + v * board.H);
				Vector3 p = b.Local(x, z, y);
				front[k] = p + normal * (float)(Signs.Thickness * 0.5);
				back[k] = p - normal * (float)(Signs.Thickness * 0.5);
				fuv[k] = Within(board.Front, u, v);
				// Seen from behind, the board runs the other way.
				buv[k] = plainBack ? Middle(Signs.GreyPatch) : Within(board.Back, 1f - u, v);
			}
			b.Fan(front, fuv, normal, Board);
			b.Fan(back, buv, -normal, Board);
			Vector2 edge = Middle(board.Back.W == 0 ? Signs.GreyPatch : Signs.WhitePatch);
			for (int k = 0; k < n; k++)
			{
				int q = (k + 1) % n;
				Vector3 along = front[q] - front[k];
				Vector3 outward = Vector3.Cross(along, normal).normalized;
				// The outline runs round anticlockwise as seen from in front; its edge faces away from the board's middle.
				Vector3 centre = (front[0] + front[n / 2]) * 0.5f;
				if (Vector3.Dot(outward, (front[k] + front[q]) * 0.5f - centre) < 0f)
				{
					outward = -outward;
				}
				b.Fan(new[] { front[k], front[q], back[q], back[k] }, new[] { edge, edge, edge, edge }, outward, Board);
			}
		}

		// ---- the hill climb ----------------------------------------------------------------------------------------

		/// <summary>
		/// The arches over the hill climb's start and finish lines (<see cref="HillClimb"/>), as the rally stage's: a post each side, a
		/// banner across, each built by the tile its middle is in, standing on the drawn ground.
		/// </summary>
		private static void ClimbParts(Builder b, Data data, int tx, int tz, float tileSize)
		{
			if (!HillClimb.Exists)
			{
				return;
			}
			foreach (double s in new[] { HillClimb.StartS, HillClimb.FinishS })
			{
				HillClimb.Post(s, 1, out double lx, out double lz);
				HillClimb.Post(s, -1, out double rx, out double rz);
				double mx = (lx + rx) * 0.5, mz = (lz + rz) * 0.5;
				if (Math.Floor(mx / tileSize) != tx || Math.Floor(mz / tileSize) != tz)
				{
					continue;
				}
				HillClimb.At(s, out double _, out double _, out double dx, out double dz);
				float top = float.MinValue;
				foreach ((double px, double pz) in new[] { (lx, lz), (rx, rz) })
				{
					GroundFooting(px, pz, dx, dz, 1.6, 1.6, out float y, out float extra);
					b.Solid(px, pz, y, dx, dz, 1.6f, 1.6f, 24f + extra, Metal);
					top = Math.Max(top, y + extra + 24f);
				}
				double width = Math.Sqrt((lx - rx) * (lx - rx) + (lz - rz) * (lz - rz));
				b.Solid(mx, mz, top - 7f, -dz, dx, (float)(width + 1.6), 1.0f, 6f, Banner);
				data.Footprints.Add((mx, mz, 1.0));
			}
		}

		// ---- the rally stage ---------------------------------------------------------------------------------------

		/// <summary>
		/// The rally stage's straw bales on the outside of its tightest corners and the arches over its start and finish lines
		/// (<see cref="Rally"/>), each bale and arch built by the tile its middle is in, standing on the drawn ground.
		/// </summary>
		private static void RallyParts(Builder b, Data data, int tx, int tz, float tileSize)
		{
			if (!Rally.Exists)
			{
				return;
			}
			foreach (Rally.Bales row in Rally.Corners)
			{
				for (double s = row.S0; s <= row.S1 + 0.01; s += Rally.BaleLength)
				{
					Rally.Bale(row, s, out double x, out double z, out double dx, out double dz);
					if (Math.Floor(x / tileSize) != tx || Math.Floor(z / tileSize) != tz)
					{
						continue;
					}
					// Laid end to end with no gap, so a car that runs wide meets a wall of straw, not posts.
					GroundFooting(x, z, dx, dz, Rally.BaleLength, Rally.BaleDepth, out float y, out float extra);
					b.Solid(x, z, y, dx, dz, (float)Rally.BaleLength, (float)Rally.BaleDepth, Rally.BaleHeight + extra, Straw);
				}
			}
			// The arches: a post each side, a banner across, facing the way the cars come (the finish arch the cars arriving, the start
			// arch the cars waiting on the line).
			foreach (double s in new[] { Rally.FinishS, Rally.StartS })
			{
				Rally.Post(s, 1, out double lx, out double lz);
				Rally.Post(s, -1, out double rx, out double rz);
				double mx = (lx + rx) * 0.5, mz = (lz + rz) * 0.5;
				if (Math.Floor(mx / tileSize) != tx || Math.Floor(mz / tileSize) != tz)
				{
					continue;
				}
				float top = float.MinValue;
				foreach ((double px, double pz) in new[] { (lx, lz), (rx, rz) })
				{
					GroundFooting(px, pz, Rally.DirX, Rally.DirZ, 1.6, 1.6, out float y, out float extra);
					b.Solid(px, pz, y, Rally.DirX, Rally.DirZ, 1.6f, 1.6f, 24f + extra, Metal);
					top = Math.Max(top, y + extra + 24f);
				}
				double width = Math.Sqrt((lx - rx) * (lx - rx) + (lz - rz) * (lz - rz));
				// Along across the stage (to its left), so the banner's faces look up and down the straight.
				b.Solid(mx, mz, top - 7f, -Rally.DirZ, Rally.DirX, (float)(width + 1.6), 1.0f, 6f, Banner);
				data.Footprints.Add((mx, mz, 1.0));
			}
		}

		/// <summary>
		/// Where a box w along (dx, dz) by d across, centred at (x, z), stands on the drawn ground: its base (a scene height) a little under
		/// its lowest corner or middle, and how much higher the highest is (added to its walls).
		/// </summary>
		private static void GroundFooting(double x, double z, double dx, double dz, double w, double d, out float y, out float extra)
		{
			double low = WorldGen.Height(x, z), high = low;
			for (int a = -1; a <= 1; a += 2)
			{
				for (int c = -1; c <= 1; c += 2)
				{
					double h = WorldGen.Height(x + dx * w * 0.5 * a - dz * d * 0.5 * c, z + dz * w * 0.5 * a + dx * d * 0.5 * c);
					low = Math.Min(low, h);
					high = Math.Max(high, h);
				}
			}
			y = (float)low - 0.3f;
			extra = (float)(high - low) + 0.3f;
		}

		// ---- where -------------------------------------------------------------------------------------------------

		/// <summary>The houses on the plots along one piece of a road (between samples i and i + 1), both sides (<see cref="Plots.Along"/>).</summary>
		private static void Plots(Builder b, Data data, int r, Network.Road road, int i)
		{
			List<HalfGripOpenWorld.Plots.Plot> plots = plotsOfThread ??= new List<HalfGripOpenWorld.Plots.Plot>();
			plots.Clear();
			HalfGripOpenWorld.Plots.Along(r, road, i, plots);
			foreach (HalfGripOpenWorld.Plots.Plot p in plots)
			{
				ulong h = p.Hash;
				int side = p.Side;
				double dx = p.Dx, dz = p.Dz;
				if (p.Towers)
				{
					// Back from the paving's edge all along its front (a road widened for a bay widens under a tower's 40 or so).
					double at = p.K * p.Spacing, half = Math.Max(Network.Widened(road, at), Math.Max(Network.Widened(road, at - 25.0), Network.Widened(road, at + 25.0)));
					Tower(b, data, r, p.Px, p.Pz, dx * side, dz * side, p.Nx, p.Nz, half, p.From, h);
					continue;
				}
				bool terrace = p.Terrace, high = p.High, village = p.Village, thatched = p.Thatched;
				double width = p.Width, depth = p.Depth, setback = p.Setback, cx = p.Cx, cz = p.Cz;
				int floors = p.Floors;
				Look look = Look.Of(WallFor(h, terrace, village), RoofFor(h, terrace, village), floors * Storey);
				if (thatched)
				{
					look.Roof = Thatch;
					look.Wall = Unit(h, 11) < 0.6 ? White : Stone;
				}
				if (floors >= 4)
				{
					look.Roof = Flat;
				}
				// Sashes in towns and terraces, casements more often out in the villages.
				look.Style = Unit(h, 9) < (terrace ? 0.8 : village ? 0.35 : 0.55) ? Sash : Casement;
				// A terrace's roofs stop short of the party walls; detached houses are hipped as often as gabled, more so when low.
				look.EndOver = terrace ? 0.15f : 0.8f;
				look.Hip = !terrace && !thatched && width > depth + 4.0 && Unit(h, 12) < (floors == 1 ? 0.6 : 0.4);
				look.Chimneys = Unit(h, 13) < 0.25 ? 0 : Unit(h, 13) < 0.75 ? 1 : 2;
				int bays = Math.Max(1, (int)Math.Round(width / Bay));
				if (high)
				{
					// A shop on the ground floor of every high-street building: its front (the road side) a shopfront, in one of four colours.
					look.Front = Shopfront;
					look.Variant = (int)(Unit(h, 7) * 4.0);
				}
				else
				{
					// A terrace's door at one end of its front (they pair up along the row), a detached house's in its middle.
					look.Door = terrace ? (Unit(h, 14) < 0.5 ? 0 : bays - 1) : bays / 2;
				}
				// The house's frame turned so its across axis points away from the road on this side.
				if (House(b, data, r, setback, cx, cz, dx * side, dz * side, width, depth, look, out float floor) && !terrace && !thatched && Unit(h, 8) < 0.4)
				{
					Wing(b, data, r, setback, cx, cz, dx * side, dz * side, width, depth, look, floor, h);
				}
			}
		}

		/// <summary>Each tile worker's own list of plots: tiles are built on several workers at once, and one shared list was filled by two
		/// of them together ("Collection was modified", the tile lost).</summary>
		[ThreadStatic]
		private static List<HalfGripOpenWorld.Plots.Plot> plotsOfThread;

		/// <summary>
		/// The shops facing a market place from behind it: a terrace of three and four storeys with shopfronts, along its back, their fronts
		/// a little behind its paving, each kept only where it fits clear of the roads behind (as any house on its plot).
		/// </summary>
		private static void Market(Builder b, Data data, Town.Lot lot)
		{
			const double width = 25.5, depth = 26.0;
			// The fronts stand behind the lot's back edge, measured from its road's edge as a house's setback is.
			double setback = Network.Verge + lot.D + 3.0;
			for (int k = 0; k < 5; k++)
			{
				double u = (k - 2) * 26.0;
				ulong h = Noise.Mix(Salt ^ lot.Hash ^ (ulong)k * 0x9E3779B97F4A7C15UL);
				Town.World(lot, u, lot.D + 3.0 + depth * 0.5, out double cx, out double cz);
				int floors = 3 + (int)(Unit(h, 3) * 2.0);
				Look look = Look.Of(WallFor(h, true, false), RoofFor(h, true, false), floors * Storey);
				look.Style = Sash;
				look.EndOver = 0.15f;
				look.Chimneys = Unit(h, 13) < 0.5 ? 1 : 2;
				look.Front = Shopfront;
				look.Variant = (int)(Unit(h, 7) * 4.0);
				House(b, data, lot.Road, setback, cx, cz, lot.Dx, lot.Dz, width, depth, look, out float _);
			}
		}

		/// <summary>A house's walls: brick and render in town, more render, whitewash and stone in a village; terraces in rows of brick and colour.</summary>
		private static int WallFor(ulong h, bool terrace, bool village)
		{
			int[] choices = village ? new[] { Stone, Stone, White, Render, Brick, Rose, Stock }
				: terrace ? new[] { Brick, Brick, Stock, Stock, Render, White, Sage, Rose }
				: new[] { Brick, Brick, Brick, Render, Render, White, Stock, Sage };
			return choices[Math.Min(choices.Length - 1, (int)(Unit(h, 5) * choices.Length))];
		}

		/// <summary>A house's roof: slate on town terraces, clay tiles in the suburbs, a mix in the villages.</summary>
		private static int RoofFor(ulong h, bool terrace, bool village)
		{
			int[] choices = terrace ? new[] { Slate, Slate, Slate, RedTile }
				: village ? new[] { Slate, Slate, RedTile, BrownTile }
				: new[] { RedTile, RedTile, BrownTile, Slate };
			return choices[Math.Min(choices.Length - 1, (int)(Unit(h, 6) * choices.Length))];
		}

		/// <summary>
		/// A wing at the back of a detached house, if it fits: a storey lower (at least one), narrower, its ridge running back from the
		/// house's at right angles, standing on the house's floor (or a little higher where the ground rises behind).
		/// </summary>
		private static void Wing(Builder b, Data data, int own, double front, double cx, double cz, double dx, double dz, double w, double d, Look house, float floor, ulong h)
		{
			double nx = -dz, nz = dx;
			double ww = Math.Max(14.0, w * (0.35 + 0.15 * Unit(h, 15))), wd = 12.0 + 6.0 * Unit(h, 16);
			// Off to one side of the back, overlapping the house by 2 so the two read as one building.
			double shift = (Unit(h, 17) < 0.5 ? -1.0 : 1.0) * (w - ww) * 0.5;
			double wx = cx + dx * shift + nx * (d * 0.5 + wd * 0.5 - 2.0), wz = cz + dz * shift + nz * (d * 0.5 + wd * 0.5 - 2.0);
			if (!HalfGripOpenWorld.Plots.Fits(own, front + d - 2.0, wx, wz, dx, dz, ww, wd, 1.5, out double lo, out double hi))
			{
				return;
			}
			float wingFloor = Math.Max(floor, (float)hi + 0.6f);
			if (wingFloor - floor > 3f)
			{
				return;
			}
			Look look = house;
			look.Walls = Math.Max(Storey, house.Walls - Storey);
			look.Plinth = wingFloor - (float)(lo - 0.6);
			look.Hip = false;
			look.EndOver = 0.6f;
			look.Chimneys = 0;
			look.Front = -1;
			look.Door = -1;
			// Turned so its ridge runs back from the house: along it is away from the road, its across along the road.
			b.Building(wx, wz, (float)(lo - 0.6), nx, nz, (float)wd, (float)ww, look);
			data.Footprints.Add((wx, wz, Math.Sqrt(ww * ww + wd * wd) * 0.5));
			data.Boxes.Add((wx, wz, dx, dz, ww, wd));
		}

		/// <summary>
		/// A glass tower on a plot by road <paramref name="r"/> at (px, pz), if it fits: 8 to 14 storeys (the taller the nearer the town's
		/// middle), in two or three stacked blocks, each set back from the one under it, with plant rooms on its roof.
		/// </summary>
		private static void Tower(Builder b, Data data, int r, double px, double pz, double dx, double dz, double nx, double nz, double half, double from, ulong h)
		{
			double w = 40.0 + 6.0 * Unit(h, 1), d = 34.0 + 10.0 * Unit(h, 2);
			const double setback = Network.Verge + 1.0;
			double off = half + setback + d * 0.5;
			double cx = px + nx * off, cz = pz + nz * off;
			if (!HalfGripOpenWorld.Plots.Fits(r, setback, cx, cz, dx, dz, w, d, 1.5, out double lo, out double hi))
			{
				return;
			}
			int floors = Math.Max(8, Math.Min(14, 8 + (int)((1.0 - from / TowerReach) * 4.0 + Unit(h, 3) * 3.0)));
			int tiers = Unit(h, 4) < 0.5 ? 2 : 3;
			int[] split = tiers == 2 ? new[] { (int)Math.Ceiling(floors * 0.6), 0, 0 } : new[] { (int)Math.Ceiling(floors * 0.45), (int)Math.Ceiling(floors * 0.35), 0 };
			split[tiers - 1] = floors - (tiers == 2 ? split[0] : split[0] + split[1]);
			float y = (float)(lo - 0.6);
			double tw = w, td = d;
			for (int k = 0; k < tiers; k++)
			{
				// Each block above set back all round from the one under it.
				double scale = k == 0 ? 1.0 : k == 1 ? 0.8 : 0.62;
				tw = w * scale;
				td = d * scale;
				float height = split[k] * Storey + (k == 0 ? (float)(hi - lo) + 0.6f : 0f);
				b.Box(cx, cz, y, dx, dz, (float)tw, (float)td, height, Glass, Flat);
				y += height;
			}
			// Plant rooms and, now and then, a mast.
			b.Box(cx - dx * tw * 0.2, cz - dz * tw * 0.2, y, dx, dz, (float)(tw * 0.3), (float)(td * 0.35), 5f, Metal, Flat);
			b.Box(cx + dx * tw * 0.22, cz + dz * tw * 0.22, y, dx, dz, (float)(tw * 0.2), (float)(td * 0.25), 3.5f, Metal, Flat);
			if (Unit(h, 5) < 0.4)
			{
				b.Box(cx + dx * tw * 0.3 + nx * td * 0.25, cz + dz * tw * 0.3 + nz * td * 0.25, y, dx, dz, 1f, 1f, 14f, Metal, Flat);
			}
			data.Footprints.Add((cx, cz, Math.Sqrt(w * w + d * d) * 0.5));
			data.Boxes.Add((cx, cz, dx, dz, w, d));
		}

		/// <summary>
		/// A stone church near a village's middle, a tower with a spire at its west end: the first spot, ring by ring outwards, where it
		/// fits off the roads.
		/// </summary>
		private static void Church(Builder b, Data data, Places.Place p)
		{
			ulong h = Noise.Mix(Salt ^ 0x7E3D1EUL ^ (ulong)(long)Math.Floor(p.X) * 0x632BE59BUL ^ (ulong)(long)Math.Floor(p.Z));
			const double length = 56.0, width = 22.0;
			for (double ring = 40.0; ring <= 220.0; ring += 30.0)
			{
				for (int k = 0; k < 8; k++)
				{
					double a = (k + Unit(h, 1)) * DetMath.Pi / 4.0;
					double cx = p.X + DetMath.Cos(a) * ring, cz = p.Z + DetMath.Sin(a) * ring;
					// Turned a little off east-west, as old churches are.
					double turn = (Unit(h, 2) - 0.5) * 0.4;
					double ax = DetMath.Cos(turn), az = DetMath.Sin(turn);
					if (!HalfGripOpenWorld.Plots.Fits(-1, 0.0, cx, cz, ax, az, length, width, 4.0, out double lo, out double hi))
					{
						continue;
					}
					float y = (float)(lo - 0.6), plinth = (float)(hi - lo) + 1.2f;
					// The nave: tall lancets down its sides, a steep slate roof, its door in the tower's foot.
					Look nave = Look.Of(Stone, Slate, 14f);
					nave.Style = Lancet;
					nave.Plinth = plinth;
					b.Building(cx + ax * 7.0, cz + az * 7.0, y, ax, az, 40f, 18f, nave);
					double tx = cx - ax * 20.0, tz = cz - az * 20.0;
					Look tower = Look.Of(Stone, Flat, 30f);
					tower.Style = Lancet;
					tower.Plinth = plinth;
					tower.Door = 0;
					// Turned so its front (where the door is) faces west, out of the nave's end.
					b.Building(tx, tz, y, az, -ax, 12f, 12f, tower);
					b.Spire(tx, tz, y + plinth + 30f + 1.4f, ax, az, 12.5f, 20f, Slate);
					data.Footprints.Add((cx, cz, Math.Sqrt(length * length + width * width) * 0.5));
					data.Boxes.Add((cx, cz, ax, az, length, width));
					return;
				}
			}
		}

		/// <summary>A farmhouse, a barn and a shed round a farm's yard, at angles from the farm's own hash.</summary>
		private static void Farm(Builder b, Data data, Places.Place p)
		{
			ulong h = Noise.Mix(Salt ^ (ulong)(long)Math.Floor(p.X) * 0x632BE59BUL ^ (ulong)(long)Math.Floor(p.Z));
			double a = Unit(h, 0) * 2.0 * DetMath.Pi;
			double ax = DetMath.Cos(a), az = DetMath.Sin(a);
			Look house = Look.Of(Unit(h, 1) < 0.5 ? Stone : Unit(h, 3) < 0.5 ? Render : White, Unit(h, 2) < 0.5 ? Slate : RedTile, 2f * Storey);
			house.Style = Casement;
			house.Chimneys = 2;
			house.Door = 1;
			Look barn = Look.Of(Wood, Metal, 16f);
			barn.EndOver = 0.6f;
			Look shed = Look.Of(Wood, Metal, 9f);
			shed.EndOver = 0.4f;
			(double dist, double turn, double w, double d, Look look)[] parts =
			{
				(45.0, 0.0, 24.0, 20.0, house),
				(55.0, 2.2, 50.0, 30.0, barn),
				(48.0, 4.1, 18.0, 14.0, shed),
			};
			foreach ((double dist, double turn, double w, double d, Look look) in parts)
			{
				double ca = DetMath.Cos(a + turn), sa = DetMath.Sin(a + turn);
				House(b, data, -1, 0.0, p.X + ca * dist, p.Z + sa * dist, ax, az, w, d, look, out float _);
			}
		}

		/// <summary>
		/// A house out in the country at the end of its drive (<see cref="Network.Drives"/>), its front to the drive.
		/// A bungalow or two storeys, in the farmhouses' stone, render or white, slate or tile, from its own hash; a lean-to shed at one end now and then.
		/// </summary>
		private static void Cottage(Builder b, Data data, Network.Home home)
		{
			ulong h = Noise.Mix(Salt ^ 0xC077A6EUL ^ (ulong)(long)Math.Floor(home.X) * 0x632BE59BUL ^ (ulong)(long)Math.Floor(home.Z));
			// Along the house is across the drive; its back (to the left of along) away from the road.
			double ax = home.DirZ, az = -home.DirX;
			Look look = Look.Of(Unit(h, 1) < 0.4 ? Stone : Unit(h, 3) < 0.5 ? Render : White, Unit(h, 2) < 0.6 ? Slate : RedTile, (Unit(h, 4) < 0.3 ? 1f : 2f) * Storey);
			look.Style = Casement;
			look.Chimneys = 1 + (int)(Unit(h, 5) * 2.0);
			look.Door = 1;
			House(b, data, -1, 0.0, home.X, home.Z, ax, az, Network.HomeWidth, Network.HomeDepth, look, out float _);
			if (Unit(h, 6) < 0.5)
			{
				Look shed = Look.Of(Wood, Metal, 8f);
				shed.EndOver = 0.4f;
				double side = Unit(h, 7) < 0.5 ? -1.0 : 1.0;
				double off = Network.HomeWidth * 0.5 + 9.0;
				House(b, data, -1, 0.0, home.X + ax * off * side, home.Z + az * off * side, ax, az, 12.0, 10.0, shed, out float _);
			}
		}

		/// <summary>
		/// A drive's mailbox by the road (<see cref="Network.Home"/>): a timber post a metre and a bit high and a metal box on it, its
		/// door to the road. Left out if a sign stands there, or a road or water (a road that came after the drive, a bend of the river).
		/// </summary>
		private static void Mailbox(Builder b, Data data, Network.Home home)
		{
			if (Signs.Near(home.MailX, home.MailZ, 2.0) || !Network.Claims(home.MailX, home.MailZ, -1, 0.0, 0.5) || (Rivers.Water(home.MailX, home.MailZ, out double level) && WorldGen.Height(home.MailX, home.MailZ) - Network.Lift < level + 0.5))
			{
				return;
			}
			// Along the box is towards the road.
			double ax = home.MailDirX, az = home.MailDirZ;
			float y = (float)WorldGen.Height(home.MailX, home.MailZ) - 0.4f;
			b.Solid(home.MailX, home.MailZ, y, ax, az, 0.5f, 0.5f, 4.2f, Wood);
			b.Solid(home.MailX, home.MailZ, y + 4.2f, ax, az, 2.0f, 1.1f, 1.1f, Metal);
			data.Footprints.Add((home.MailX, home.MailZ, 1.5));
		}

		/// <summary>
		/// One building, if it fits: <paramref name="w"/> along (dx, dz), <paramref name="d"/> across (to the left of (dx, dz), away
		/// from its road). <paramref name="own"/> is the road it fronts (-1 for none), its front <paramref name="front"/> from that
		/// road's edge. Its base is a little under the lowest ground under it and its ground floor a little over the highest, the plinth
		/// between taking up the slope, so its storeys (<see cref="Look.Walls"/>) and their windows stand level and whole whatever the
		/// ground does; <paramref name="floor"/> is that ground floor's scene height.
		/// </summary>
		private static bool House(Builder b, Data data, int own, double front, double cx, double cz, double dx, double dz, double w, double d, Look look, out float floor)
		{
			floor = 0f;
			if (!HalfGripOpenWorld.Plots.Fits(own, front, cx, cz, dx, dz, w, d, 1.5, out double lo, out double hi))
			{
				return false;
			}
			data.Footprints.Add((cx, cz, Math.Sqrt(w * w + d * d) * 0.5));
			data.Boxes.Add((cx, cz, dx, dz, w, d));
			float y = (float)(lo - 0.6);
			floor = (float)hi + 0.6f;
			look.Plinth = floor - y;
			b.Building(cx, cz, y, dx, dz, (float)w, (float)d, look);
			return true;
		}

		/// <summary>
		/// A park bench (1.8 m long): a wooden seat and back on two metal legs, standing on the lowest ground under it, its seat facing
		/// (Dx, Dz).
		/// </summary>
		private static void Bench(Builder b, Data data, Parks.Bench bench)
		{
			// Along the bench is to the right of the way it faces; its back is behind.
			double ax = bench.Dz, az = -bench.Dx;
			float lo = float.MaxValue;
			foreach ((double u, double v) in new[] { (-3.0, -1.0), (3.0, -1.0), (-3.0, 1.0), (3.0, 1.0) })
			{
				lo = Math.Min(lo, (float)WorldGen.Height(bench.X + ax * u + bench.Dx * v, bench.Z + az * u + bench.Dz * v));
			}
			float y = lo - 0.3f;
			foreach (double u in new[] { -2.4, 2.4 })
			{
				b.Solid(bench.X + ax * u, bench.Z + az * u, y, ax, az, 0.4f, 1.4f, 1.6f, Metal);
			}
			b.Solid(bench.X, bench.Z, y + 1.5f, ax, az, 6f, 1.6f, 0.3f, Wood);
			b.Solid(bench.X - bench.Dx * 0.8, bench.Z - bench.Dz * 0.8, y + 1.8f, ax, az, 6f, 0.3f, 1.4f, Wood);
			data.Footprints.Add((bench.X, bench.Z, 3.5));
		}

		// ---- lots --------------------------------------------------------------------------------------------------

		/// <summary>
		/// A lot of <see cref="Town"/>: its surface (car park, yard or forecourt, and paving round its building) as flat quads just over
		/// its levelled ground, a low kerb round its edge, and its building; for the retail park, lamp posts and a sign; for a filling
		/// station, a canopy over its pumps.
		/// </summary>
		private static void Lot(Builder b, Data data, Town.Lot lot)
		{
			double half = lot.W * 0.5;
			Town.Building(lot.Kind, out double bw, out double bv, out double bd);
			int variant = (int)(Town.Unit(lot.Hash, 3) * 4.0);
			switch (lot.Kind)
			{
				case LotKind.Retail:
				{
					// Two blocks of bays either side of a middle island, ends left for driving round.
					double block = Math.Floor((half - 13.0) / BayWidth) * BayWidth;
					Surface(b, lot, -half, half, 0.0, 14.0, Asphalt);
					BayRows(b, lot, 14.0, block, true);
					Surface(b, lot, -half, half, 46.0, 64.0, Asphalt);
					BayRows(b, lot, 64.0, block, true);
					Surface(b, lot, -half, half, 96.0, bv - 8.0, Asphalt);
					Surface(b, lot, -half, half, bv - 8.0, bv, Concrete);
					foreach (double v in new[] { 22.0, 38.0, 72.0, 88.0 })
					{
						Block(b, lot, 0.0, v, 0.8, 0.8, 22f, Metal, Flat);
						Block(b, lot, 0.0, v, 1.0, 4.5, 1f, Metal, Flat, -1, 0f, -1, 21f);
					}
					Block(b, lot, 0.0, bv + bd * 0.5, bw, bd, 24f, Cladding, Flat, Glass, 15f);
					Block(b, lot, 0.0, bv - 0.7, 70.0, 1.2, 7f, Sign, Flat, Sign, 7f, variant, 16f);
					break;
				}
				case LotKind.Shop:
				{
					double block = Math.Floor((lot.W - 8.0) / BayWidth) * BayWidth;
					Surface(b, lot, -half, half, 0.0, 8.0, Asphalt);
					Surface(b, lot, -half, -block * 0.5, 8.0, 8.0 + BayLength, Asphalt);
					BayRow(b, lot, -block * 0.5, block * 0.5, 8.0, 8.0 + BayLength, false);
					Surface(b, lot, block * 0.5, half, 8.0, 8.0 + BayLength, Asphalt);
					Surface(b, lot, -half, half, 8.0 + BayLength, bv, Concrete);
					Block(b, lot, 0.0, bv + bd * 0.5, bw, bd, 13f, Town.Unit(lot.Hash, 4) < 0.5 ? Brick : Render, Flat, Shopfront, Storey, variant);
					break;
				}
				case LotKind.Workshop:
					Surface(b, lot, -half, half, 0.0, bv, Concrete);
					Block(b, lot, 0.0, bv + bd * 0.5, bw, bd, 16f, Cladding, Metal);
					break;
				case LotKind.Service:
				{
					// Gravel to the back; along the back four teams' vans, each with an awning on posts beside it to work under.
					Surface(b, lot, -half, half, 0.0, lot.D, Gravel);
					for (double u = -half + 12.0; u <= half - 35.9; u += (lot.W - 48.0) / 3.0)
					{
						Block(b, lot, u, lot.D - 15.0, 10.0, 24.0, 11f, Town.Unit(lot.Hash, (int)(u + 500.0)) < 0.5 ? White : Metal, Flat);
						Block(b, lot, u + 15.0, lot.D - 28.0, 18.0, 26.0, 1.2f, Canopy, Flat, -1, 0f, -1, 9f);
						foreach ((double cu, double cv) in new[] { (6.5, -40.0), (23.5, -40.0), (6.5, -16.0), (23.5, -16.0) })
						{
							Block(b, lot, u + cu, lot.D + cv, 0.6, 0.6, 9.2f, Metal, Flat);
						}
						Town.World(lot, u, lot.D - 15.0, out double vx, out double vz);
						data.Footprints.Add((vx, vz, 13.0));
					}
					b.Apron(lot, Gravel);
					b.Kerb(lot);
					return;
				}
				case LotKind.Paddock:
				{
					// Tarmac to the back; along the back the competitors' vans, each with its open trailer beside it.
					Surface(b, lot, -half, half, 0.0, lot.D, Asphalt);
					for (double u = -half + 10.0; u <= half - 27.9; u += (lot.W - 38.0) / 3.0)
					{
						Block(b, lot, u, lot.D - 14.0, 9.0, 22.0, 10f, Town.Unit(lot.Hash, (int)(u + 500.0)) < 0.5 ? White : Metal, Flat);
						Block(b, lot, u + 12.0, lot.D - 13.0, 7.5, 20.0, 1.6f, Metal, Flat);
						Town.World(lot, u + 6.0, lot.D - 14.0, out double vx, out double vz);
						data.Footprints.Add((vx, vz, 14.0));
					}
					b.Apron(lot, Asphalt);
					b.Kerb(lot);
					return;
				}
				case LotKind.CarPark:
				{
					// A strip along the front off the road, then each aisle running back with its column of bays either side (their back
					// lines at the columns' outer edges), and a strip along the back and the sides.
					Town.CarParkRows(lot, out int aisles, out int per);
					double front = Town.CarParkFront, end = front + per * BayWidth, len = Town.CarParkBayLength;
					Surface(b, lot, -half, half, 0.0, front, Asphalt);
					Surface(b, lot, -half, half, end, lot.D, Asphalt);
					Surface(b, lot, -half, Town.CarParkAisleU(lot, 0), front, end, Asphalt);
					Surface(b, lot, Town.CarParkAisleU(lot, aisles), half, front, end, Asphalt);
					for (int k = 0; k < aisles; k++)
					{
						double u0 = Town.CarParkAisleU(lot, k);
						b.SurfaceTurned(lot, u0, u0 + len, front, end, Bays, per, 1.0, 0.0);
						Surface(b, lot, u0 + len, u0 + len + Town.CarParkAisle, front, end, Asphalt);
						b.SurfaceTurned(lot, u0 + len + Town.CarParkAisle, u0 + Town.CarParkUnit, front, end, Bays, per, 0.0, 1.0);
					}
					b.Apron(lot, Asphalt);
					b.Kerb(lot);
					return;
				}
				case LotKind.Shoopz:
					Shoopz(b, data, lot);
					return;
				case LotKind.Turning:
					Surface(b, lot, -half, half, 0.0, lot.D, Asphalt);
					b.Apron(lot, Asphalt);
					b.Kerb(lot);
					return;
				case LotKind.Market:
				{
					// Paved to the back; a stone market cross on two steps in the middle, and a row of stalls under awnings each side of it.
					Surface(b, lot, -half, half, 0.0, lot.D, Concrete);
					Block(b, lot, 0.0, lot.D * 0.5, 9.0, 9.0, 1f, Stone, Flat);
					Block(b, lot, 0.0, lot.D * 0.5, 6.0, 6.0, 2f, Stone, Flat);
					Block(b, lot, 0.0, lot.D * 0.5, 1.6, 1.6, 16f, Stone, Flat);
					Block(b, lot, 0.0, lot.D * 0.5, 4.0, 1.0, 1f, Stone, Flat, -1, 0f, -1, 13f);
					foreach (double u in new[] { -52.0, -36.0, -20.0, 20.0, 36.0, 52.0 })
					{
						Block(b, lot, u, lot.D * 0.5, 10.0, 7.0, 3f, Wood, Flat);
						Block(b, lot, u, lot.D * 0.5, 12.0, 9.0, 0.6f, Canopy, Flat, -1, 0f, -1, 8f);
						foreach ((double cu, double cv) in new[] { (-5.5, -4.0), (5.5, -4.0), (-5.5, 4.0), (5.5, 4.0) })
						{
							Block(b, lot, u + cu, lot.D * 0.5 + cv, 0.4, 0.4, 8f, Metal, Flat);
						}
						Town.World(lot, u, lot.D * 0.5, out double sx, out double sz);
						data.Footprints.Add((sx, sz, 8.0));
					}
					Town.World(lot, 0.0, lot.D * 0.5, out double mx, out double mz);
					data.Footprints.Add((mx, mz, 6.0));
					b.Apron(lot, Concrete);
					b.Kerb(lot);
					Market(b, data, lot);
					return;
				}
				default:
				{
					Surface(b, lot, -half, half, 0.0, bv, Concrete);
					// The canopy on four posts, two pumps under it.
					Block(b, lot, 0.0, 20.0, 34.0, 18.0, 2.5f, Canopy, Flat, -1, 0f, -1, 13f);
					foreach ((double u, double v) in new[] { (-14.0, 13.0), (14.0, 13.0), (-14.0, 27.0), (14.0, 27.0) })
					{
						Block(b, lot, u, v, 1.0, 1.0, 13.3f, Metal, Flat);
					}
					Block(b, lot, -7.0, 20.0, 3.0, 1.4, 5f, Canopy, Flat);
					Block(b, lot, 7.0, 20.0, 3.0, 1.4, 5f, Canopy, Flat);
					Block(b, lot, 0.0, bv + bd * 0.5, bw, bd, 11f, Render, Flat, Shopfront, Storey, variant);
					break;
				}
			}
			// The strip out to the verge's foot where the road bends away, and paving round the building and behind it.
			b.Apron(lot, lot.Kind == LotKind.Retail || lot.Kind == LotKind.Shop ? Asphalt : Concrete);
			Surface(b, lot, -half, -bw * 0.5, bv, bv + bd, Concrete);
			Surface(b, lot, bw * 0.5, half, bv, bv + bd, Concrete);
			Surface(b, lot, -half, half, bv + bd, lot.D, Concrete);
			b.Kerb(lot);
			Town.World(lot, 0.0, bv + bd * 0.5, out double cx, out double cz);
			data.Footprints.Add((cx, cz, Math.Sqrt(bw * bw + bd * bd) * 0.5));
		}

		/// <summary>
		/// Shoopz (<see cref="LotKind.Shoopz"/>), laid out as <see cref="Town"/>'s constants say: tarmac with the canopy's concrete under it, the
		/// six islands each with a pump either end and the canopy's posts at their ends, the canopy (red all round, SHOOPZ on its front and
		/// back), the two rows of bays nosed in towards the store, a walk along the store's front, the store (brick, a shopfront along its
		/// front, a red band round its top with SHOOPZ over the door) and the price pylon by the road at the right-hand corner.
		/// </summary>
		private static void Shoopz(Builder b, Data data, Town.Lot lot)
		{
			double half = lot.W * 0.5;
			double c0 = Town.ShoopzCanopyV - Town.ShoopzCanopyD * 0.5, c1 = Town.ShoopzCanopyV + Town.ShoopzCanopyD * 0.5, cw = Town.ShoopzCanopyW * 0.5;
			double bays = Town.ShoopzPerRow * Town.ShoopzBayWidth * 0.5, len = Town.ShoopzBayLength;
			double sv0 = Town.ShoopzStoreV, sv1 = Town.ShoopzStoreV + Town.ShoopzStoreD, sw = Town.ShoopzStoreW * 0.5;
			Surface(b, lot, -half, half, 0.0, c0, Asphalt);
			Surface(b, lot, -half, -cw, c0, c1, Asphalt);
			Surface(b, lot, -cw, cw, c0, c1, Concrete);
			Surface(b, lot, cw, half, c0, c1, Asphalt);
			Surface(b, lot, -half, half, c1, Town.ShoopzRowA, Asphalt);
			foreach (double row in new[] { Town.ShoopzRowA, Town.ShoopzRowB })
			{
				Surface(b, lot, -half, -bays, row, row + len, Asphalt);
				BayRow(b, lot, -bays, bays, row, row + len, false);
				Surface(b, lot, bays, half, row, row + len, Asphalt);
			}
			Surface(b, lot, -half, half, Town.ShoopzRowA + len, Town.ShoopzRowB, Asphalt);
			Surface(b, lot, -half, half, Town.ShoopzRowB + len, sv0, Concrete);
			Surface(b, lot, -half, -sw, sv0, sv1, Asphalt);
			Surface(b, lot, sw, half, sv0, sv1, Asphalt);
			Surface(b, lot, -half, half, sv1, lot.D, Concrete);
			b.Apron(lot, Asphalt);
			b.Kerb(lot);

			// The islands, each with its pumps and the canopy's posts at its ends (the posts on the islands, out of the cars' way).
			double iw = Town.ShoopzIslandW, id = Town.ShoopzIslandD, cv = Town.ShoopzCanopyV;
			foreach (double u in Town.ShoopzIslands)
			{
				Block(b, lot, u, cv, iw, id, 0.6f, Concrete, Flat);
				Block(b, lot, u, cv - 1.8, 1.6, 1.8, 5.5f, ShoopzRed, Flat);
				Block(b, lot, u, cv + 1.8, 1.6, 1.8, 5.5f, ShoopzRed, Flat);
				Block(b, lot, u, cv - id * 0.5 + 0.8, 1.0, 1.0, 13.8f, Metal, Flat);
				Block(b, lot, u, cv + id * 0.5 - 0.8, 1.0, 1.0, 13.8f, Metal, Flat);
			}
			Block(b, lot, 0.0, cv, Town.ShoopzCanopyW, Town.ShoopzCanopyD, 2.5f, ShoopzRed, Flat, -1, 0f, -1, 13.5f);
			Panel(b, lot, 0.0, c0 - 0.05, 13.75f, 22.0, 2.0f, false);
			Panel(b, lot, 0.0, c1 + 0.05, 13.75f, 22.0, 2.0f, true);

			// The store, its red band round the top and the sign over the door.
			Block(b, lot, 0.0, (sv0 + sv1) * 0.5, Town.ShoopzStoreW, Town.ShoopzStoreD, 14f, Brick, Flat, Shopfront, Storey, 0);
			Block(b, lot, 0.0, (sv0 + sv1) * 0.5, Town.ShoopzStoreW + 1.2, Town.ShoopzStoreD + 1.2, 3f, ShoopzRed, Flat, -1, 0f, -1, 12.2f);
			Panel(b, lot, 0.0, sv0 - 0.65, 12.4f, 15.0, 2.6f, false);

			// The price pylon by the road, at the right-hand front corner, its sign both ways.
			double pu = half - 8.0, pv = 6.0;
			Block(b, lot, pu, pv, 1.2, 1.2, 24f, Metal, Flat);
			Block(b, lot, pu, pv, 14.0, 1.0, 5f, ShoopzRed, Flat, -1, 0f, -1, 19.5f);
			Panel(b, lot, pu, pv - 0.55, 20.2f, 12.5, 3.6f, false);
			Panel(b, lot, pu, pv + 0.55, 20.2f, 12.5, 3.6f, true);

			Town.World(lot, 0.0, (sv0 + sv1) * 0.5, out double cx, out double cz);
			data.Footprints.Add((cx, cz, Math.Sqrt(Town.ShoopzStoreW * Town.ShoopzStoreW + Town.ShoopzStoreD * Town.ShoopzStoreD) * 0.5));
		}

		/// <summary>
		/// A SHOOPZ sign on a lot: <paramref name="w"/> by <paramref name="h"/>, its bottom edge centred u along and v back,
		/// <paramref name="lift"/> over the surface there, facing the road (or away from it, <paramref name="back"/>), reading left to right.
		/// </summary>
		private static void Panel(Builder b, Town.Lot lot, double u, double v, float lift, double w, float h, bool back)
		{
			Town.World(lot, u, v, out double x, out double z);
			float y = (float)(Town.Surface(lot, u) + Network.Lift) + lift;
			b.Panel(x, z, y, back ? -lot.Dx : lot.Dx, back ? -lot.Dz : lot.Dz, (float)w, h, ShoopzSign);
		}

		/// <summary>Two rows of bays back to back from <paramref name="v0"/>, each side of a middle island if <paramref name="island"/>.</summary>
		private static void BayRows(Builder b, Town.Lot lot, double v0, double block, bool island)
		{
			double half = lot.W * 0.5;
			for (int row = 0; row < 2; row++)
			{
				double a = v0 + row * BayLength, c = a + BayLength;
				// The first row's back at the second's: cars park nose to nose.
				bool back = row == 0;
				Surface(b, lot, -half, -3.0 - block, a, c, Asphalt);
				BayRow(b, lot, -3.0 - block, -3.0, a, c, !back);
				Surface(b, lot, -3.0, 3.0, a, c, Concrete);
				BayRow(b, lot, 3.0, 3.0 + block, a, c, !back);
				Surface(b, lot, 3.0 + block, half, a, c, Asphalt);
			}
		}

		/// <summary>A row of bays from u0 to u1 (a whole number of bays), v0 to v1 deep; its back line at v1, or at v0 if <paramref name="flip"/>.</summary>
		private static void BayRow(Builder b, Town.Lot lot, double u0, double u1, double v0, double v1, bool flip)
		{
			b.Surface(lot, u0, u1, v0, v1, Bays, 0.0, (u1 - u0) / BayWidth, flip ? 1.0 : 0.0, flip ? 0.0 : 1.0);
		}

		/// <summary>A plain stretch of a lot's surface, its texture laid at 8 units a repeat.</summary>
		private static void Surface(Builder b, Town.Lot lot, double u0, double u1, double v0, double v1, int material)
		{
			if (u1 - u0 < 0.01 || v1 - v0 < 0.01)
			{
				return;
			}
			b.Surface(lot, u0, u1, v0, v1, material, u0 / 8.0, u1 / 8.0, v0 / 8.0, v1 / 8.0);
		}

		/// <summary>
		/// A box on a lot, <paramref name="w"/> along the road by <paramref name="d"/> deep, centred u along and v back: standing on the
		/// lot's surface (its base a little under it, its walls running down to the lower end where the lot slopes), or raised
		/// <paramref name="lift"/> over the surface at its middle.
		/// </summary>
		private static void Block(Builder b, Town.Lot lot, double u, double v, double w, double d, float h, int wall, int roof, int front = -1, float frontH = 0f, int variant = -1, float lift = 0f)
		{
			Town.World(lot, u, v, out double x, out double z);
			float y, extra = 0f;
			if (lift > 0f)
			{
				y = (float)(Town.Surface(lot, u) + Network.Lift) + lift;
			}
			else
			{
				double low = Math.Min(Town.Surface(lot, u - w * 0.5), Town.Surface(lot, u + w * 0.5));
				extra = (float)(Math.Abs(lot.Grade) * w) + 0.3f;
				y = (float)(low + Network.Lift) - 0.3f;
			}
			b.Box(x, z, y, lot.Dx, lot.Dz, (float)w, (float)d, h + extra, wall, roof, front, frontH + extra, variant);
		}

		/// <summary>A number from 0 to 1 from hash <paramref name="h"/>, the <paramref name="k"/>th of several.</summary>
		private static double Unit(ulong h, int k)
		{
			return (Noise.Mix(h + (ulong)k) >> 11) * (1.0 / 9007199254740992.0);
		}

		// ---- the mesh ----------------------------------------------------------------------------------------------

		/// <summary>Collects the boxes and roofs of a tile into one mesh, a triangle list per material.</summary>
		private sealed class Builder
		{
			private readonly double ox, oz;
			private readonly List<Vector3> v = new List<Vector3>();
			private readonly List<Vector3> n = new List<Vector3>();
			private readonly List<Vector2> uv = new List<Vector2>();
			private readonly List<int>[] tris = new List<int>[Count];

			internal Builder(double ox, double oz)
			{
				this.ox = ox;
				this.oz = oz;
				for (int k = 0; k < Count; k++)
				{
					tris[k] = new List<int>();
				}
			}

			/// <summary>
			/// A box standing on <paramref name="y"/>, <paramref name="w"/> along (dx, dz) and <paramref name="d"/> across, walls
			/// <paramref name="h"/> high, with a pitched roof (ridge along the width, gables at the ends), a flat one, or none. With a
			/// <paramref name="front"/> material, the bottom <paramref name="frontH"/> of the front wall (the one facing away from across,
			/// towards the road) is that, in colour <paramref name="variant"/> for a material that has four (shopfronts, signs).
			/// </summary>
			internal void Box(double cx, double cz, float y, double dx, double dz, float w, float d, float h, int wall, int roof, int front = -1, float frontH = 0f, int variant = -1)
			{
				// The lots' buildings and vans: plain walls (an atlas wall's front the bottom frontH of it, as on any other), no parapet.
				Look look = Look.Of(wall, roof, h);
				look.Style = PlainRow;
				look.Front = front;
				look.Variant = variant;
				look.FrontH = frontH;
				look.Parapet = false;
				Building(cx, cz, y, dx, dz, w, d, look, frontH);
			}

			/// <summary>
			/// A building standing on <paramref name="y"/> (a scene height), <paramref name="w"/> along (dx, dz) and <paramref name="d"/>
			/// across, as <paramref name="k"/> says: a plinth, then its storeys, then its roof. An atlas wall is drawn a storey at a time
			/// (whole windows, a door in its bay, plain gables); any other wall tiles its texture over the whole face as it always has, the
			/// bottom <paramref name="frontH"/> of its front in the front material.
			/// </summary>
			internal void Building(double cx, double cz, float y, double dx, double dz, float w, float d, Look k, float frontH = 0f)
			{
				Vector3 c = new Vector3((float)(cx - ox), y, (float)(cz - oz));
				Vector3 along = new Vector3((float)dx, 0f, (float)dz);
				Vector3 across = new Vector3((float)-dz, 0f, (float)dx);
				Vector3 a = along * (w * 0.5f), b = across * (d * 0.5f);
				Vector3 p0 = c - a - b, p1 = c + a - b, p2 = c + a + b, p3 = c - a + b;
				bool atlas = Atlas(k.Wall);
				float top = k.Plinth + k.Walls;
				if (atlas)
				{
					Facade(p0, p1, k, -across, true);
					Facade(p1, p2, k, along, false);
					Facade(p2, p3, k, across, false);
					Facade(p3, p0, k, -along, false);
				}
				else
				{
					if (k.Front >= 0)
					{
						float lower = Mathf.Min(frontH, top);
						Vector3 split = Vector3.up * lower, up = Vector3.up * top;
						float bays = Mathf.Max(1f, Mathf.Round(w / Bay));
						bool four = k.Front == Shopfront || k.Front == Sign;
						float v0 = four ? Mathf.Max(0, k.Variant) * 0.25f : 0f, v1 = four ? v0 + 0.25f : lower / Storey;
						Quad(p0, p1, p0 + split, p1 + split, -across, k.Front, 0f, bays, v0, v1);
						if (top > lower)
						{
							Quad(p0 + split, p1 + split, p0 + up, p1 + up, -across, k.Wall, 0f, bays, lower / Storey, top / Storey);
						}
					}
					else
					{
						Wall(p0, p1, top, k.Wall, -across);
					}
					Wall(p1, p2, top, k.Wall, along);
					Wall(p2, p3, top, k.Wall, across);
					Wall(p3, p0, top, k.Wall, -along);
				}
				if (k.Roof == None)
				{
					return;
				}
				Vector3 eave = Vector3.up * top;
				if (k.Roof == Flat)
				{
					Quad(p0 + eave, p1 + eave, p3 + eave, p2 + eave, Vector3.up, k.Roof, w / Bay, d / Bay);
					Quad(p0 + eave, p1 + eave, p3 + eave, p2 + eave, Vector3.down, k.Roof, w / Bay, d / Bay);
					if (atlas && k.Parapet)
					{
						Parapet(new[] { p0 + eave, p1 + eave, p2 + eave, p3 + eave }, c + eave, k.Wall);
					}
					return;
				}
				Roof(c, along, across, w, d, top, k, atlas);
			}

			/// <summary>
			/// One wall of an atlas building, bottom edge p to q, facing <paramref name="facing"/>: the plinth (the top of the plinth row
			/// at the ground floor), then a quad per storey, each the wall's whole length and a whole number of bays, reading the window
			/// row (or on the front's ground storey, the shopfront, or the door row in the door's bay).
			/// </summary>
			private void Facade(Vector3 p, Vector3 q, Look k, Vector3 facing, bool front)
			{
				float len = (q - p).magnitude;
				int bays = Mathf.Max(1, Mathf.RoundToInt(len / Bay));
				Vector3 up = Vector3.up;
				// Where the wall is cut along: at the door's bay if it has one, and every band of it cut there alike, so no edge of one quad
				// ends part way along another's (a T-junction opens hairline cracks).
				int door = front && k.Door >= 0 && k.Front < 0 ? Mathf.Min(k.Door, bays - 1) : -1;
				int[] cuts = door >= 0 ? new[] { 0, door, door + 1, bays } : new[] { 0, bays };
				if (k.Plinth > 0.01f)
				{
					// Read down from the row's top, at the walls' scale, so its coping line sits at the floor (squeezed past a storey).
					float share = Mathf.Min(1f, k.Plinth / Storey);
					for (int i = 0; i + 1 < cuts.Length; i++)
					{
						Vector3 s0 = p + (q - p) * ((float)cuts[i] / bays), s1 = p + (q - p) * ((float)cuts[i + 1] / bays);
						Quad(s0, s1, s0 + up * k.Plinth, s1 + up * k.Plinth, facing, k.Wall, cuts[i], cuts[i + 1], Row(PlinthRow, 1f - share), Row(PlinthRow, 1f));
					}
				}
				if (front && k.Front >= 0 && k.FrontH > 0f)
				{
					// A lot's shop: the front material up to FrontH, plain wall over it.
					float split = Mathf.Min(k.FrontH, k.Plinth + k.Walls);
					bool four = k.Front == Shopfront || k.Front == Sign;
					float f0 = four ? Mathf.Max(0, k.Variant) * 0.25f : 0f, f1 = four ? f0 + 0.25f : 1f;
					Quad(p, q, p + up * split, q + up * split, facing, k.Front, 0f, bays, f0, f1);
					if (k.Plinth + k.Walls > split + 0.01f)
					{
						Span(p, q, up * split, up * (k.Plinth + k.Walls), 0, bays, bays, k.Wall, PlainRow, facing);
					}
					return;
				}
				int storeys = Mathf.Max(1, Mathf.RoundToInt(k.Walls / Storey));
				float sh = k.Walls / storeys;
				for (int s = 0; s < storeys; s++)
				{
					Vector3 lo = up * (k.Plinth + s * sh), hi = up * (k.Plinth + (s + 1) * sh);
					if (s == 0 && front && k.Front >= 0)
					{
						bool four = k.Front == Shopfront || k.Front == Sign;
						float v0 = four ? Mathf.Max(0, k.Variant) * 0.25f : 0f, v1 = four ? v0 + 0.25f : 1f;
						Quad(p + lo, q + lo, p + hi, q + hi, facing, k.Front, 0f, bays, v0, v1);
						continue;
					}
					for (int i = 0; i + 1 < cuts.Length; i++)
					{
						Span(p, q, lo, hi, cuts[i], cuts[i + 1], bays, k.Wall, s == 0 && cuts[i] == door ? DoorRow : k.Style, facing);
					}
				}
				float tuck = Tuck(k);
				if (tuck > 0f)
				{
					// On up into a pitched roof's slab, in plain wall (see Roof).
					float top = k.Plinth + k.Walls;
					for (int i = 0; i + 1 < cuts.Length; i++)
					{
						Vector3 s0 = p + (q - p) * ((float)cuts[i] / bays), s1 = p + (q - p) * ((float)cuts[i + 1] / bays);
						Quad(s0 + up * top, s1 + up * top, s0 + up * (top + tuck), s1 + up * (top + tuck), facing, k.Wall, cuts[i], cuts[i + 1], Row(PlainRow, 0f), Row(PlainRow, tuck / Storey));
					}
				}
			}

			/// <summary>Bays <paramref name="b0"/> to <paramref name="b1"/> of <paramref name="bays"/> along wall p-q, from lo to hi up it, reading atlas row <paramref name="row"/>.</summary>
			private void Span(Vector3 p, Vector3 q, Vector3 lo, Vector3 hi, int b0, int b1, int bays, int material, int row, Vector3 facing)
			{
				if (b1 <= b0)
				{
					return;
				}
				Vector3 s = p + (q - p) * ((float)b0 / bays), e = p + (q - p) * ((float)b1 / bays);
				Quad(s + lo, e + lo, s + hi, e + hi, facing, material, b0, b1, Row(row, 0f), Row(row, 1f));
			}

			/// <summary>The texture's v at height <paramref name="t"/> (0 bottom, 1 top) up atlas row <paramref name="row"/>, kept a hair inside it so point sampling never reads the next row.</summary>
			private static float Row(int row, float t)
			{
				const float px = 20f, inset = 0.25f;
				return (row * px + inset + t * (px - 2f * inset)) / (AtlasRows * px);
			}

			/// <summary>How thick a roof slab is: deep thatch, thin sheet, tiles and slate between.</summary>
			private static float Thick(int roof)
			{
				return roof == Thatch ? 2.4f : roof == Metal ? 0.5f : 1.1f;
			}

			/// <summary>How far a pitched roof's walls carry on up into its slab (inside it, never through its top).</summary>
			private static float Tuck(Look k)
			{
				return k.Roof == None || k.Roof == Flat ? 0f : Mathf.Min(0.6f, Thick(k.Roof) * 0.5f);
			}

			/// <summary>
			/// A pitched roof over walls <paramref name="top"/> high: a slab as thick as its covering (tiles, slate, deep thatch, thin
			/// sheet) with an underside, a fascia along its eaves and barge boards up its verges, so it reads as a roof from any side and
			/// never as a sheet of paper. Gabled (ridge along the width, gable walls at its ends) or hipped (sloping on all four sides, its
			/// ridge shortened so every slope has the same pitch). Its underside meets the walls' tops; chimneys stand through it.
			/// </summary>
			private void Roof(Vector3 c, Vector3 along, Vector3 across, float w, float d, float top, Look k, bool atlas)
			{
				bool thatch = k.Roof == Thatch;
				float half = d * 0.5f;
				// About 48 degrees, a usual pitch (thatch steeper): shallower, and from the street the near slope hides behind the front wall's top.
				float rise = thatch ? Mathf.Min(d * 0.65f, 18f) : Mathf.Min(d * 0.55f, 16f);
				float slope = rise / half;
				float over = thatch ? 1.8f : 1.2f;
				// The eaves dropped so the underside's plane passes through the walls' tops: no gap under the eaves to see into the roof.
				float drop = over * slope;
				float thick = Thick(k.Roof);
				// The edges in the covering's own stuff for thatch (the straw's ends) and sheet; painted boards otherwise. Under thatch, timber.
				int trim = thatch ? Thatch : k.Roof == Metal ? Metal : Trim;
				int soffit = thatch ? Wood : trim;
				bool hip = k.Hip && w > d + 1f;
				float ends = hip ? over : k.EndOver;
				float ridgeHalf = hip ? w * 0.5f - half : w * 0.5f + ends;
				Vector3 a = along * (w * 0.5f + ends), b = across * (half + over);
				Vector3 eave = Vector3.up * (top - drop), ridge = Vector3.up * (top + rise);
				Vector3 e0 = c - a - b + eave, e1 = c + a - b + eave, e2 = c + a + b + eave, e3 = c - a + b + eave;
				Vector3 r0 = c - along * ridgeHalf + ridge, r1 = c + along * ridgeHalf + ridge;
				// The walls carried on up into the slab: two faces that only meet on a line leave a crack of sky between them at a distance.
				// (An atlas wall's band is drawn with its facade, cut where its storeys are.)
				float tuck = Tuck(k);
				if (!atlas)
				{
					Vector3 wa = along * (w * 0.5f), wb = across * half, lo = Vector3.up * top, hi = Vector3.up * (top + tuck);
					Vector3[] corner = { c - wa - wb, c + wa - wb, c + wa + wb, c - wa + wb };
					Vector3[] facing = { -across, along, across, -along };
					for (int i = 0; i < 4; i++)
					{
						Vector3 s = corner[i], e = corner[(i + 1) % 4];
						float u = Mathf.Max(1f, Mathf.Round((e - s).magnitude / Bay));
						Quad(s + lo, e + lo, s + hi, e + hi, facing[i], k.Wall, 0f, u, top / Storey, (top + tuck) / Storey);
					}
				}
				Facet(new[] { e0, e1, r1, r0 }, thick, k.Roof, soffit);
				Facet(new[] { e3, e2, r1, r0 }, thick, k.Roof, soffit);
				Edge(e0, e1, thick, trim, c);
				Edge(e3, e2, thick, trim, c);
				if (hip)
				{
					Facet(new[] { e0, e3, r0 }, thick, k.Roof, soffit);
					Facet(new[] { e1, e2, r1 }, thick, k.Roof, soffit);
					Edge(e0, e3, thick, trim, c);
					Edge(e1, e2, thick, trim, c);
				}
				else
				{
					Edge(e0, r0, thick, trim, c);
					Edge(e3, r0, thick, trim, c);
					Edge(e1, r1, thick, trim, c);
					Edge(e2, r1, thick, trim, c);
					// The gables, both faces (from inside, under the overhang, they would be see-through), plain in an atlas wall; raised
					// with the walls' band into the slab, so their sloping edges are hidden in it rather than meeting the underside on a line.
					Vector3 wa = along * (w * 0.5f), wb = across * half, wall = Vector3.up * (top + tuck), apex = Vector3.up * (top + rise + tuck);
					Gable(c - wa - wb + wall, c - wa + wb + wall, c - wa + apex, -along, k.Wall, atlas, d);
					Gable(c + wa - wb + wall, c + wa + wb + wall, c + wa + apex, along, k.Wall, atlas, d);
				}
				if (k.Chimneys > 0 && atlas)
				{
					// On the ridge just inside a gable wall (on a hipped roof, at the ridge's ends: one if they are close), up through the
					// roof and past its top.
					float at = hip ? Mathf.Max(0f, ridgeHalf - 1f) : w * 0.5f - 2.2f;
					int stacks = hip && at < 2.5f ? 1 : k.Chimneys;
					float low = top + rise * 0.4f, high = top + rise + thick + 4.5f;
					for (int s = 0; s < stacks; s++)
					{
						Chimney(c + along * (s == 0 ? at : -at), along, across, low, high, k.Wall);
					}
				}
			}

			/// <summary>
			/// One face of a roof slab: its underside given (eave edge first), the top as far again straight up, the covering's texture laid
			/// along the eave and up the slope (a bay a repeat), the underside in <paramref name="soffit"/>.
			/// </summary>
			private void Facet(Vector3[] under, float thick, int roof, int soffit)
			{
				Vector3 normal = Vector3.Cross(under[1] - under[0], under[2] - under[0]).normalized;
				if (normal.y < 0f)
				{
					normal = -normal;
				}
				Vector3 e = (under[1] - under[0]).normalized;
				Vector3 s = Vector3.Cross(normal, e);
				if (s.y < 0f)
				{
					s = -s;
				}
				Vector3[] over = new Vector3[under.Length];
				Vector2[] uvs = new Vector2[under.Length];
				for (int i = 0; i < under.Length; i++)
				{
					over[i] = under[i] + Vector3.up * thick;
					Vector3 r = under[i] - under[0];
					uvs[i] = new Vector2(Vector3.Dot(r, e) / Bay, Vector3.Dot(r, s) / Bay);
				}
				Fan(over, uvs, normal, roof);
				Fan(under, uvs, -normal, soffit);
			}

			/// <summary>A roof slab's edge from p to q (on its underside), <paramref name="thick"/> high, facing away from the building's middle <paramref name="c"/>.</summary>
			private void Edge(Vector3 p, Vector3 q, float thick, int material, Vector3 c)
			{
				Vector3 outward = Vector3.Cross(q - p, Vector3.up);
				outward.y = 0f;
				Vector3 mid = (p + q) * 0.5f - c;
				mid.y = 0f;
				if (Vector3.Dot(outward, mid) < 0f)
				{
					outward = -outward;
				}
				float len = (q - p).magnitude;
				Quad(p, q, p + Vector3.up * thick, q + Vector3.up * thick, outward.normalized, material, 0f, len / Bay, 0f, thick / Storey);
			}

			/// <summary>A gable, both faces: an atlas wall's plain row stretched over it, any other wall's texture tiled.</summary>
			private void Gable(Vector3 p, Vector3 q, Vector3 apex, Vector3 facing, int wall, bool atlas, float d)
			{
				if (!atlas)
				{
					Triangle(p, q, apex, facing, wall);
					Triangle(p, q, apex, -facing, wall);
					return;
				}
				float u = d / Bay;
				Vector2[] uvs = { new Vector2(0f, Row(PlainRow, 0f)), new Vector2(u, Row(PlainRow, 0f)), new Vector2(u * 0.5f, Row(PlainRow, 1f)) };
				Fan(new[] { p, q, apex }, uvs, facing, wall);
				Fan(new[] { p, q, apex }, uvs, -facing, wall);
			}

			/// <summary>A chimney stack (3.4 by 2.4) centred on <paramref name="at"/>, from <paramref name="low"/> to <paramref name="high"/> over the base, in the wall's plain row, a coping on top.</summary>
			private void Chimney(Vector3 at, Vector3 along, Vector3 across, float low, float high, int wall)
			{
				Vector3 a = along * 1.7f, b = across * 1.2f, lo = Vector3.up * low, hi = Vector3.up * high;
				Vector3[] p = { at - a - b, at + a - b, at + a + b, at - a + b };
				Vector3[] facing = { -across, along, across, -along };
				for (int i = 0; i < 4; i++)
				{
					Vector3 s = p[i], e = p[(i + 1) % 4];
					float u = (e - s).magnitude / Bay;
					Quad(s + lo, e + lo, s + hi, e + hi, facing[i], wall, 0f, u, Row(PlainRow, 0f), Row(PlainRow, 1f));
				}
				Vector3 cap = a * 1.15f, capB = b * 1.25f, capLo = hi, capHi = hi + Vector3.up * 0.7f;
				Vector3[] q = { at - cap - capB, at + cap - capB, at + cap + capB, at - cap + capB };
				for (int i = 0; i < 4; i++)
				{
					Vector3 s = q[i], e = q[(i + 1) % 4];
					Quad(s + capLo, e + capLo, s + capHi, e + capHi, facing[i], Trim, 0f, 0.5f, 0f, 0.1f);
				}
				Quad(q[0] + capHi, q[1] + capHi, q[3] + capHi, q[2] + capHi, Vector3.up, Flat, 0f, 0.5f, 0f, 0.3f);
				// Its underside, where it overhangs the stack: open, it would show the sky through the cap from below.
				Quad(q[0] + capLo, q[1] + capLo, q[3] + capLo, q[2] + capLo, Vector3.down, Trim, 0f, 0.5f, 0f, 0.3f);
			}

			/// <summary>
			/// A parapet round a flat roof whose corners are <paramref name="corners"/> (in order round it): a band of plain wall past the
			/// roof, its inside face set in by a coping's width, and the coping over the top.
			/// </summary>
			private void Parapet(Vector3[] corners, Vector3 middle, int wall)
			{
				const float high = 1.4f, inset = 0.5f;
				Vector3 up = Vector3.up * high;
				int n = corners.Length;
				Vector3[] inner = new Vector3[n];
				for (int i = 0; i < n; i++)
				{
					Vector3 toward = middle - corners[i];
					toward.y = 0f;
					// Corners of a rectangle: in along both sides is in along the diagonal by inset times root two.
					inner[i] = corners[i] + toward.normalized * inset * 1.4142f;
				}
				for (int i = 0; i < n; i++)
				{
					int j = (i + 1) % n;
					Vector3 outward = Vector3.Cross(corners[j] - corners[i], Vector3.up);
					if (Vector3.Dot(outward, (corners[i] + corners[j]) * 0.5f - middle) < 0f)
					{
						outward = -outward;
					}
					outward.Normalize();
					float u = (corners[j] - corners[i]).magnitude / Bay;
					float v0 = Row(PlainRow, 0f), v1 = Row(PlainRow, high / Storey);
					Quad(corners[i], corners[j], corners[i] + up, corners[j] + up, outward, wall, 0f, u, v0, v1);
					Quad(inner[i], inner[j], inner[i] + up, inner[j] + up, -outward, wall, 0f, u, v0, v1);
					Quad(corners[i] + up, corners[j] + up, inner[i] + up, inner[j] + up, Vector3.up, Trim, 0f, u, 0f, 0.1f);
				}
			}

			/// <summary>A small box all of one material, top and sides (a bench's seat, its legs): <paramref name="w"/> along (dx, dz), <paramref name="d"/> across, <paramref name="h"/> high.</summary>
			/// <summary>
			/// A flat panel showing its texture once (a sign's face): <paramref name="w"/> along (dx, dz) and <paramref name="h"/> high from
			/// <paramref name="y"/>, its bottom edge centred on (cx, cz), facing to the right of (dx, dz) turned back, i.e. (dz, -dx), so it
			/// reads left to right from there.
			/// </summary>
			internal void Panel(double cx, double cz, float y, double dx, double dz, float w, float h, int material)
			{
				Vector3 c = new Vector3((float)(cx - ox), y, (float)(cz - oz));
				Vector3 a = new Vector3((float)dx, 0f, (float)dz) * (w * 0.5f), up = Vector3.up * h;
				Quad(c - a, c + a, c - a + up, c + a + up, new Vector3((float)dz, 0f, (float)-dx), material, 0f, 1f, 0f, 1f);
			}

			internal void Solid(double cx, double cz, float y, double dx, double dz, float w, float d, float h, int material)
			{
				Vector3 c = new Vector3((float)(cx - ox), y, (float)(cz - oz));
				Vector3 along = new Vector3((float)dx, 0f, (float)dz);
				Vector3 across = new Vector3((float)-dz, 0f, (float)dx);
				Vector3 a = along * (w * 0.5f), b = across * (d * 0.5f), up = Vector3.up * h;
				Vector3 p0 = c - a - b, p1 = c + a - b, p2 = c + a + b, p3 = c - a + b;
				Quad(p0, p1, p0 + up, p1 + up, -across, material, w / Bay, h / Storey);
				Quad(p1, p2, p1 + up, p2 + up, along, material, d / Bay, h / Storey);
				Quad(p2, p3, p2 + up, p3 + up, across, material, w / Bay, h / Storey);
				Quad(p3, p0, p3 + up, p0 + up, -along, material, d / Bay, h / Storey);
				Quad(p0 + up, p1 + up, p3 + up, p2 + up, Vector3.up, material, w / Bay, d / Bay);
			}

			/// <summary>World point (x, z) at scene height <paramref name="y"/>, in the tile's frame.</summary>
			internal Vector3 Local(double x, double z, float y)
			{
				return new Vector3((float)(x - ox), y, (float)(z - oz));
			}

			/// <summary>A flat convex polygon (its points in order round it), facing <paramref name="facing"/>, with a texture coordinate per point.</summary>
			internal void Fan(Vector3[] points, Vector2[] uvs, Vector3 facing, int material)
			{
				int i = v.Count;
				for (int k = 0; k < points.Length; k++)
				{
					v.Add(points[k]);
					uv.Add(uvs[k]);
					n.Add(facing);
				}
				for (int k = 1; k + 1 < points.Length; k++)
				{
					Add(material, i, i + k, i + k + 1, facing);
				}
			}

			/// <summary>A square post <paramref name="side"/> across, standing on <paramref name="y"/>, <paramref name="h"/> high, in one plain colour of the atlas.</summary>
			internal void Pole(double cx, double cz, float y, float side, float h, int material, Vector2 at)
			{
				Vector3 c = Local(cx, cz, y);
				Vector3 a = Vector3.right * (side * 0.5f), b = Vector3.forward * (side * 0.5f), up = Vector3.up * h;
				Vector3[] p = { c - a - b, c + a - b, c + a + b, c - a + b };
				Vector3[] facing = { Vector3.back, Vector3.right, Vector3.forward, Vector3.left };
				Vector2[] same = { at, at, at, at };
				for (int k = 0; k < 4; k++)
				{
					Fan(new[] { p[k], p[(k + 1) % 4], p[(k + 1) % 4] + up, p[k] + up }, same, facing[k], material);
				}
				Fan(new[] { p[0] + up, p[1] + up, p[2] + up, p[3] + up }, same, Vector3.up, material);
			}

			/// <summary>A four-sided spire standing on <paramref name="y"/>, <paramref name="side"/> across its base, <paramref name="h"/> high.</summary>
			internal void Spire(double cx, double cz, float y, double dx, double dz, float side, float h, int material)
			{
				Vector3 c = new Vector3((float)(cx - ox), y, (float)(cz - oz));
				Vector3 along = new Vector3((float)dx, 0f, (float)dz) * (side * 0.5f);
				Vector3 across = new Vector3((float)-dz, 0f, (float)dx) * (side * 0.5f);
				Vector3 top = c + Vector3.up * h;
				Vector3[] corners = { c - along - across, c + along - across, c + along + across, c - along + across };
				for (int k = 0; k < 4; k++)
				{
					Vector3 p = corners[k], q = corners[(k + 1) % 4];
					Vector3 mid = (p + q) * 0.5f - c;
					Vector3 facing = (mid.normalized * h + Vector3.up * mid.magnitude).normalized;
					Triangle(p, q, top, facing, material);
				}
				// Its base, facing down: a spire a little wider than its tower would otherwise be see-through under the overhang.
				Quad(corners[0], corners[1], corners[3], corners[2], Vector3.down, Flat, side / Bay, side / Bay);
			}

			/// <summary>
			/// A stretch of a lot's surface, u0 to u1 along and v0 to v1 back (see <see cref="Town.Local"/>), on its plane; its texture
			/// from (tu0, tv0) at (u0, v0) to (tu1, tv1) at (u1, v1).
			/// </summary>
			internal void Surface(Town.Lot lot, double u0, double u1, double v0, double v1, int material, double tu0, double tu1, double tv0, double tv1)
			{
				Vector3 a = Point(lot, u0, v0, 0.0), b = Point(lot, u1, v0, 0.0), c = Point(lot, u0, v1, 0.0), d = Point(lot, u1, v1, 0.0);
				Vector3 facing = (Vector3.up - new Vector3((float)lot.Dx, 0f, (float)lot.Dz) * (float)lot.Grade).normalized;
				Quad(a, b, c, d, facing, material, (float)tu0, (float)tu1, (float)tv0, (float)tv1);
			}

			/// <summary>
			/// A stretch of a lot's surface as <see cref="Surface"/>, its texture turned a quarter: its u (a row of <paramref name="count"/>
			/// along it) running back with v from v0 to v1, its v across from <paramref name="tv0"/> at u0 to <paramref name="tv1"/> at u1 (a
			/// column of bays down a car park's aisle).
			/// </summary>
			internal void SurfaceTurned(Town.Lot lot, double u0, double u1, double v0, double v1, int material, double count, double tv0, double tv1)
			{
				Vector3 a = Point(lot, u0, v0, 0.0), b = Point(lot, u1, v0, 0.0), c = Point(lot, u0, v1, 0.0), d = Point(lot, u1, v1, 0.0);
				Vector3 facing = (Vector3.up - new Vector3((float)lot.Dx, 0f, (float)lot.Dz) * (float)lot.Grade).normalized;
				int i = v.Count;
				v.Add(a);
				v.Add(b);
				v.Add(c);
				v.Add(d);
				uv.Add(new Vector2(0f, (float)tv0));
				uv.Add(new Vector2(0f, (float)tv1));
				uv.Add(new Vector2((float)count, (float)tv0));
				uv.Add(new Vector2((float)count, (float)tv1));
				for (int k = 0; k < 4; k++)
				{
					n.Add(facing);
				}
				Add(material, i, i + 1, i + 2, facing);
				Add(material, i + 2, i + 1, i + 3, facing);
			}

			/// <summary>
			/// A low kerb round a lot's edge: from the surface's edge out and down under the ground, so the surface never shows a gap or a
			/// lip where it meets the ground or the road's verge. The front runs along the verge's foot.
			/// </summary>
			internal void Kerb(Town.Lot lot)
			{
				List<(double u, double v)> outline = Front(lot);
				outline.Add((lot.W * 0.5, lot.D));
				outline.Add((-lot.W * 0.5, lot.D));
				for (int k = 0; k < outline.Count; k++)
				{
					(double u0, double v0) = outline[k];
					(double u1, double v1) = outline[(k + 1) % outline.Count];
					double len = Math.Sqrt((u1 - u0) * (u1 - u0) + (v1 - v0) * (v1 - v0));
					if (len < 0.01)
					{
						continue;
					}
					// Outward, in the lot's frame: the outline runs round with the lot on its left.
					double ou = (v1 - v0) / len * 1.5, ov = -(u1 - u0) / len * 1.5;
					Vector3 p = Point(lot, u0, v0, 0.0), q = Point(lot, u1, v1, 0.0);
					Vector3 po = Point(lot, u0 + ou, v0 + ov, -0.6), qo = Point(lot, u1 + ou, v1 + ov, -0.6);
					Vector3 outward = ((po + qo) - (p + q)).normalized;
					Quad(p, q, po, qo, (outward + Vector3.up * 2f).normalized, Concrete, 0f, (float)(len / 8.0), 0f, 0.2f);
				}
			}

			/// <summary>The strip of a lot's surface in front of its front line, out to the foot of the road's verge.</summary>
			internal void Apron(Town.Lot lot, int material)
			{
				List<(double u, double v)> front = Front(lot);
				Vector3 facing = (Vector3.up - new Vector3((float)lot.Dx, 0f, (float)lot.Dz) * (float)lot.Grade).normalized;
				for (int k = 0; k + 1 < front.Count; k++)
				{
					(double u0, double v0) = front[k];
					(double u1, double v1) = front[k + 1];
					if (v0 > -0.01 && v1 > -0.01)
					{
						continue;
					}
					Quad(Point(lot, u0, v0, 0.0), Point(lot, u1, v1, 0.0), Point(lot, u0, 0.0, 0.0), Point(lot, u1, 0.0, 0.0), facing, material, (float)(u0 / 8.0), (float)(u1 / 8.0), (float)(Math.Min(v0, v1) / 8.0), 0f);
				}
			}

			/// <summary>The foot of the verge in front of a lot, left to right across its width, as lot-frame points.</summary>
			private static List<(double u, double v)> Front(Town.Lot lot)
			{
				List<(double u, double v)> points = new List<(double, double)>();
				double half = lot.W * 0.5;
				points.Add((-half, Town.Foot(lot, -half)));
				for (int k = 0; k < lot.Foot.Length; k++)
				{
					double u = -half - Town.Pad + k * Town.FrontStep;
					if (u > -half + 0.01 && u < half - 0.01)
					{
						points.Add((u, lot.Foot[k]));
					}
				}
				points.Add((half, Town.Foot(lot, half)));
				return points;
			}

			/// <summary>Lot-frame point (u, v), <paramref name="dy"/> over the lot's surface, in the tile's frame.</summary>
			private Vector3 Point(Town.Lot lot, double u, double v, double dy)
			{
				Town.World(lot, u, v, out double x, out double z);
				return new Vector3((float)(x - ox), (float)(Town.Surface(lot, u) + Network.Lift + dy), (float)(z - oz));
			}

			/// <summary>A wall from bottom edge (p, q) up <paramref name="h"/>, facing <paramref name="facing"/>; a window to a bay and a storey.</summary>
			private void Wall(Vector3 p, Vector3 q, float h, int material, Vector3 facing)
			{
				float len = (q - p).magnitude;
				Quad(p, q, p + Vector3.up * h, q + Vector3.up * h, facing, material, Mathf.Max(1f, Mathf.Round(len / Bay)), h / Storey);
			}

			/// <summary>A quad a-b (bottom or one edge), c-d (the opposite edge), facing <paramref name="facing"/>, its texture repeated (u, v) times.</summary>
			private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 facing, int material, float u, float vv)
			{
				Quad(a, b, c, d, facing, material, 0f, u, 0f, vv);
			}

			/// <summary>A quad as above, its texture from (u0, v0) at a to (u1, v1) at d.</summary>
			private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 facing, int material, float u0, float u1, float v0, float v1)
			{
				int i = v.Count;
				v.Add(a);
				v.Add(b);
				v.Add(c);
				v.Add(d);
				uv.Add(new Vector2(u0, v0));
				uv.Add(new Vector2(u1, v0));
				uv.Add(new Vector2(u0, v1));
				uv.Add(new Vector2(u1, v1));
				for (int k = 0; k < 4; k++)
				{
					n.Add(facing);
				}
				Add(material, i, i + 1, i + 2, facing);
				Add(material, i + 2, i + 1, i + 3, facing);
			}

			private void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 facing, int material)
			{
				int i = v.Count;
				v.Add(a);
				v.Add(b);
				v.Add(c);
				float w = (b - a).magnitude / Bay;
				uv.Add(new Vector2(0f, 0f));
				uv.Add(new Vector2(w, 0f));
				uv.Add(new Vector2(w * 0.5f, 0.6f));
				for (int k = 0; k < 3; k++)
				{
					n.Add(facing);
				}
				Add(material, i, i + 1, i + 2, facing);
			}

			private void Add(int material, int a, int b, int c, Vector3 facing)
			{
				List<int> list = tris[material];
				list.Add(a);
				if (Vector3.Dot(Vector3.Cross(v[b] - v[a], v[c] - v[a]), facing) >= 0f)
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

			internal RoadMeshData Done()
			{
				if (v.Count == 0)
				{
					return null;
				}
				int[][] t = new int[Count][];
				for (int k = 0; k < Count; k++)
				{
					t[k] = tris[k].ToArray();
				}
				return new RoadMeshData { Vertices = v.ToArray(), Normals = n.ToArray(), Uv = uv.ToArray(), Triangles = t };
			}
		}

		// ---- looks -------------------------------------------------------------------------------------------------

		/// <summary>
		/// The materials, in submesh order, on the given lit shader: pixel-art walls with a window to a bay and storey, roofs, and the lots'
		/// surfaces (drawn finer, 4 pixels a unit, so bay lines are crisp lines rather than blocks).
		/// </summary>
		internal static Material[] Materials(Shader shader)
		{
			Material[] m = new Material[Count];
			Color frame = new Color(0.92f, 0.92f, 0.90f), dark = new Color(0.22f, 0.23f, 0.24f);
			m[Brick] = Make(shader, WallAtlas(new Color(0.56f, 0.29f, 0.22f), Bond.Brick, frame, new Color(0.12f, 0.20f, 0.36f), 11), "Brick");
			m[Render] = Make(shader, WallAtlas(new Color(0.86f, 0.80f, 0.66f), Bond.Render, frame, new Color(0.14f, 0.34f, 0.22f), 12), "Render");
			m[White] = Make(shader, WallAtlas(new Color(0.90f, 0.90f, 0.87f), Bond.Render, dark, new Color(0.10f, 0.10f, 0.11f), 13), "White");
			m[Stone] = Make(shader, WallAtlas(new Color(0.60f, 0.57f, 0.51f), Bond.Stone, frame, new Color(0.42f, 0.24f, 0.14f), 14), "Stone");
			m[Wood] = Make(shader, Planks(new Color(0.46f, 0.22f, 0.16f)), "Wood");
			m[RedTile] = Make(shader, Tiles(new Color(0.64f, 0.28f, 0.20f), 0.05f), "Red Tile");
			m[Slate] = Make(shader, Tiles(new Color(0.29f, 0.31f, 0.35f), 0.035f), "Slate");
			m[Metal] = Make(shader, Rows(new Color(0.48f, 0.50f, 0.50f)), "Metal");
			m[Flat] = Make(shader, Plain(new Color(0.40f, 0.40f, 0.40f)), "Flat Roof");
			m[Glass] = Make(shader, CurtainWall(), "Glass");
			m[Shopfront] = Make(shader, Shopfronts(), "Shopfront");
			m[Cladding] = Make(shader, Ribs(new Color(0.60f, 0.63f, 0.64f)), "Cladding");
			m[Sign] = Make(shader, SignBands(), "Sign");
			m[Canopy] = Make(shader, CanopyTexture(), "Canopy");
			m[Asphalt] = Make(shader, Paved(new Color(0.25f, 0.25f, 0.27f), false), "Car Park");
			m[Bays] = Make(shader, BayTexture(), "Bays");
			m[Concrete] = Make(shader, Paved(new Color(0.62f, 0.61f, 0.58f), true), "Concrete");
			m[GarageDoor] = Make(shader, GarageDoors(), "Garage Door");
			m[Seats] = Make(shader, SeatRows(), "Stand Seats");
			m[Gravel] = Make(shader, GravelTexture(), "Gravel");
			m[Straw] = Make(shader, StrawTexture(), "Straw");
			m[Banner] = Make(shader, BannerTexture(), "Banner");
			m[Board] = Make(shader, SignAtlas(), "Road Signs");
			m[Stock] = Make(shader, WallAtlas(new Color(0.74f, 0.62f, 0.42f), Bond.Brick, frame, new Color(0.08f, 0.08f, 0.09f), 15), "Stock Brick");
			m[Sage] = Make(shader, WallAtlas(new Color(0.68f, 0.74f, 0.64f), Bond.Render, frame, new Color(0.50f, 0.14f, 0.14f), 16), "Sage");
			m[Rose] = Make(shader, WallAtlas(new Color(0.86f, 0.68f, 0.64f), Bond.Render, frame, new Color(0.16f, 0.24f, 0.40f), 17), "Rose");
			m[BrownTile] = Make(shader, Pantiles(new Color(0.50f, 0.30f, 0.22f)), "Pantiles");
			m[Thatch] = Make(shader, ThatchTexture(), "Thatch");
			m[Trim] = Make(shader, Plain(new Color(0.91f, 0.90f, 0.86f)), "Trim");
			m[ShoopzRed] = Make(shader, Plain(ShoopzColour), "Shoopz Red");
			m[ShoopzSign] = Make(shader, ShoopzLettering(), "Shoopz Sign");
			return m;
		}

		private static Material Make(Shader shader, Texture2D texture, string name)
		{
			Material m = new Material(shader) { name = "OpenWorld " + name, hideFlags = HideFlags.HideAndDontSave };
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
			if (m.HasProperty("_Smoothness"))
			{
				m.SetFloat("_Smoothness", 0.05f);
			}
			return m;
		}

		private static Texture2D New(int w, int h, bool mips = false)
		{
			return new Texture2D(w, h, TextureFormat.RGBA32, mips) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
		}

		/// <summary>
		/// The road signs' lettering atlas (<see cref="Signs.Atlas"/>), point-filtered so the letters stay crisp pixels close up, with
		/// mipmaps so they fade rather than shimmer far off.
		/// </summary>
		internal static Texture2D SignAtlas()
		{
			if (Signs.Atlas == null || Signs.AtlasW == 0)
			{
				Texture2D blank = New(4, 4);
				blank.Apply();
				return blank;
			}
			Texture2D t = new Texture2D(Signs.AtlasW, Signs.AtlasH, TextureFormat.RGBA32, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
			Color32[] pixels = new Color32[Signs.AtlasW * Signs.AtlasH];
			byte[] a = Signs.Atlas;
			for (int k = 0; k < pixels.Length; k++)
			{
				pixels[k] = new Color32(a[k * 4], a[k * 4 + 1], a[k * 4 + 2], 255);
			}
			t.SetPixels32(pixels);
			t.Apply(true);
			return t;
		}

		/// <summary>The colours of the four shopfronts and signs.</summary>
		private static readonly Color[] Brands = { new Color(0.72f, 0.16f, 0.14f), new Color(0.14f, 0.45f, 0.26f), new Color(0.15f, 0.30f, 0.62f), new Color(0.86f, 0.66f, 0.12f) };

		private static float Grain(int x, int y, int salt)
		{
			return ((int)(Noise.Mix((ulong)(y * 977 + x) + (ulong)salt * 0x9E3779B9UL) >> 61) - 3.5f) * 0.012f;
		}

		/// <summary>One bay of one storey of a curtain wall: a mullion, a spandrel band at the floor, and glass with a glint.</summary>
		private static Texture2D CurtainWall()
		{
			Texture2D t = New(8, 10);
			Color glass = new Color(0.30f, 0.44f, 0.56f), light = new Color(0.52f, 0.66f, 0.76f), mullion = new Color(0.66f, 0.70f, 0.72f), spandrel = new Color(0.22f, 0.27f, 0.32f);
			for (int y = 0; y < 10; y++)
			{
				for (int x = 0; x < 8; x++)
				{
					Color c = x == 0 ? mullion : y <= 1 ? spandrel : (x + y) % 6 == 0 && y > 3 ? light : glass;
					if (x > 0 && y > 1)
					{
						c *= 1f - (y - 2) * 0.02f;
					}
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>
		/// A shop's ground floor, a bay wide (16 by 20 pixels, as the wall atlases): a stall riser, a big window in a frame with a door
		/// in the brand's colour on one side, and a fascia over it with a cornice and lettering; four colours stacked (a quarter of the
		/// texture each, picked by a quad's v).
		/// </summary>
		private static Texture2D Shopfronts()
		{
			Texture2D t = New(16, 80);
			Color glass = new Color(0.18f, 0.23f, 0.29f), shine = new Color(0.36f, 0.44f, 0.52f), frame = new Color(0.90f, 0.90f, 0.88f);
			Color riser = new Color(0.28f, 0.28f, 0.30f), letter = new Color(0.97f, 0.96f, 0.90f), cornice = new Color(0.80f, 0.79f, 0.75f);
			for (int k = 0; k < 4; k++)
			{
				Color brand = Brands[k];
				for (int y = 0; y < 20; y++)
				{
					for (int x = 0; x < 16; x++)
					{
						Color c;
						if (y >= 18)
						{
							c = y == 19 ? cornice : cornice * 0.8f;
						}
						else if (y >= 14)
						{
							// The fascia: lettering on its middle two rows, a letter's gaps from a hash so the bays read as words.
							bool text = (y == 15 || y == 16) && x > 0 && x < 15 && (Noise.Mix((ulong)(k * 32 + x)) & 3) != 0;
							c = text ? letter : y == 14 ? brand * 0.7f : brand;
						}
						else if (y <= 1)
						{
							c = y == 1 ? frame : riser;
						}
						else if (x == 0 || x == 15 || y == 13)
						{
							c = frame;
						}
						else if (x >= 11 && x <= 14)
						{
							// A door in the brand's colour, glazed in its upper half.
							c = x == 11 ? frame : y >= 8 && y <= 11 && x >= 12 && x <= 13 ? glass : brand * 0.75f;
						}
						else
						{
							c = x == 5 ? frame : (x + 20 - y) % 6 == 0 ? shine : glass;
						}
						c.a = 1f;
						t.SetPixel(x, k * 20 + y, c);
					}
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>Profiled metal cladding: vertical ribs.</summary>
		private static Texture2D Ribs(Color metal)
		{
			// Two ribs to a bay (4 pixels, about 4 units apart: a lit edge, the sheet, its shadow), with mipmaps. Ribs a pixel apart with
			// no mipmaps broke up into moiré stripes beyond a few car lengths, pinkish under the scene's grading.
			Texture2D t = New(8, 10, true);
			float[] shade = { 1.08f, 1f, 1f, 0.84f };
			for (int y = 0; y < 10; y++)
			{
				for (int x = 0; x < 8; x++)
				{
					Color c = metal * shade[x % 4];
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		/// <summary>A sign board: a band of colour with white lettering, four colours stacked like the shopfronts.</summary>
		private static Texture2D SignBands()
		{
			Texture2D t = New(8, 40);
			for (int k = 0; k < 4; k++)
			{
				for (int y = 0; y < 10; y++)
				{
					for (int x = 0; x < 8; x++)
					{
						bool text = y >= 3 && y <= 6 && x != 7 && (Noise.Mix((ulong)(k * 80 + y * 8 + x) + 0x51UL) & 3) != 0;
						Color c = y == 0 || y == 9 ? new Color(0.9f, 0.9f, 0.88f) : text ? new Color(0.98f, 0.97f, 0.92f) : Brands[k];
						c.a = 1f;
						t.SetPixel(x, k * 10 + y, c);
					}
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>A filling station's canopy fascia: white with a coloured stripe.</summary>
		private static Texture2D CanopyTexture()
		{
			Texture2D t = New(8, 10);
			for (int y = 0; y < 10; y++)
			{
				for (int x = 0; x < 8; x++)
				{
					Color c = y >= 3 && y <= 6 ? Brands[0] : new Color(0.93f, 0.93f, 0.91f);
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>8 by 8 units of asphalt or concrete at 4 pixels a unit; concrete in slabs with joints at its edges.</summary>
		private static Texture2D Paved(Color colour, bool joints)
		{
			Texture2D t = New(32, 32, true);
			for (int y = 0; y < 32; y++)
			{
				for (int x = 0; x < 32; x++)
				{
					float g = Grain(x, y, joints ? 7 : 3) * 2f;
					Color c = new Color(colour.r + g, colour.g + g, colour.b + g);
					if (joints && (x == 0 || y == 0 || x == 16))
					{
						c *= 0.82f;
					}
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		/// <summary>One parking bay (9 by 16 units) at 4 pixels a unit: asphalt, a white line down each side and across its back.</summary>
		private static Texture2D BayTexture()
		{
			Texture2D t = New(36, 64, true);
			Color line = new Color(0.90f, 0.90f, 0.86f), asphalt = new Color(0.25f, 0.25f, 0.27f);
			for (int y = 0; y < 64; y++)
			{
				for (int x = 0; x < 36; x++)
				{
					float g = Grain(x, y, 3) * 2f;
					Color c = x == 0 || x == 35 || y >= 62 ? line : new Color(asphalt.r + g, asphalt.g + g, asphalt.b + g);
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		/// <summary>How a wall's face is laid: render (a fine grain), brick (courses and staggered joints, each brick its own shade), stone (larger blocks).</summary>
		private enum Bond
		{
			Render,
			Brick,
			Stone,
		}

		/// <summary>
		/// A wall atlas: <see cref="AtlasRows"/> rows of one bay by one storey (16 by 20 pixels, two to a unit), from the bottom a sash
		/// window (two over two, a stone sill, a lintel), a casement (three lights and a transom), a church's lancet (leaded glass under
		/// a pointed head), a front door (panelled, in its colour, a fanlight and a step), plain wall, and the plinth (darker, a coping
		/// line at its top). Point-filtered, the pixels read as pixel art close up like the game's own.
		/// </summary>
		private static Texture2D WallAtlas(Color wall, Bond bond, Color frame, Color door, int salt)
		{
			const int w = 16, rh = 20;
			Texture2D t = New(w, rh * AtlasRows);
			Color glass = new Color(0.15f, 0.19f, 0.26f), shine = new Color(0.36f, 0.44f, 0.54f);
			Color sill = bond == Bond.Render ? Color.Lerp(wall, Color.white, 0.5f) : new Color(0.84f, 0.82f, 0.77f);
			for (int row = 0; row < AtlasRows; row++)
			{
				for (int y = 0; y < rh; y++)
				{
					for (int x = 0; x < w; x++)
					{
						int gy = row * rh + y;
						Color c = Face(wall, bond, x, y, gy, salt);
						switch (row)
						{
							case Sash:
								// Opening x 4-12, y 5-16: a frame round it, a glazing bar down the middle and the meeting rail across.
								if (x >= 4 && x <= 12 && y >= 5 && y <= 16)
								{
									bool edge = x == 4 || x == 12 || y == 5 || y == 16 || x == 8 || y == 11;
									c = edge ? frame : Pane(glass, shine, x, y);
								}
								else if (y == 4 && x >= 3 && x <= 13)
								{
									c = sill;
								}
								else if (y == 3 && x >= 4 && x <= 12)
								{
									c = c * 0.78f;
								}
								else if (y == 17 && x >= 3 && x <= 13 && bond != Bond.Render)
								{
									// A lintel: a soldier course over brick, a dressed stone over stone.
									c = bond == Bond.Brick ? wall * (x % 2 == 0 ? 0.80f : 0.88f) : sill * 0.95f;
								}
								break;
							case Casement:
								// Opening x 2-13, y 6-15: mullions at 6 and 9, a transom at 12.
								if (x >= 2 && x <= 13 && y >= 6 && y <= 15)
								{
									bool edge = x == 2 || x == 13 || y == 6 || y == 15 || x == 6 || x == 9 || y == 12;
									c = edge ? frame : Pane(glass, shine, x, y);
								}
								else if (y == 5 && x >= 1 && x <= 14)
								{
									c = sill;
								}
								else if (y == 4 && x >= 2 && x <= 13)
								{
									c = c * 0.78f;
								}
								else if (y == 16 && x >= 1 && x <= 14 && bond != Bond.Render)
								{
									c = bond == Bond.Brick ? wall * (x % 2 == 0 ? 0.80f : 0.88f) : sill * 0.95f;
								}
								break;
							case Lancet:
							{
								// x 5-10, y 2-18, its head pointed: the dressing round it in pale stone, leaded glass inside.
								int inX = Math.Min(x - 5, 10 - x), top = 18 - (inX == 0 ? 2 : inX == 1 ? 1 : 0);
								if (x >= 5 && x <= 10 && y >= 2 && y <= top)
								{
									bool edge = x == 5 || x == 10 || y == 2 || y == top || (x <= 6 || x >= 9) && y >= 16;
									if (edge)
									{
										c = sill;
									}
									else
									{
										int tone = (int)(Noise.Mix((ulong)((y / 2) * 7 + x)) % 4);
										c = tone == 0 ? new Color(0.30f, 0.14f, 0.16f) : tone == 1 ? new Color(0.48f, 0.38f, 0.16f) : new Color(0.14f, 0.18f, 0.30f);
										if (y % 3 == 0)
										{
											c *= 0.6f;
										}
									}
								}
								break;
							}
							case DoorRow:
								// The door x 5-10, y 1-13, in its frame; a fanlight y 15-16; a step under it.
								if (y == 0 && x >= 3 && x <= 12)
								{
									c = sill;
								}
								else if (x >= 4 && x <= 11 && y >= 1 && y <= 17)
								{
									if (x == 4 || x == 11 || y == 14 || y == 17)
									{
										c = frame;
									}
									else if (y >= 15)
									{
										c = Pane(glass, shine, x, y);
									}
									else
									{
										// Four panels: their edges a shade darker; a brass knob.
										bool panel = (x == 6 || x == 9) && (y >= 3 && y <= 6 || y >= 8 && y <= 12) || (y == 3 || y == 6 || y == 8 || y == 12) && x >= 6 && x <= 9;
										c = x == 9 && y == 7 ? new Color(0.80f, 0.66f, 0.24f) : panel ? door * 0.72f : door;
									}
								}
								break;
							case PlinthRow:
								c = bond == Bond.Render ? Face(new Color(0.46f, 0.46f, 0.46f), Bond.Render, x, y, gy, salt + 1) : c * 0.72f;
								if (y == rh - 1)
								{
									c = sill * 0.92f;
								}
								break;
						}
						c.a = 1f;
						t.SetPixel(x, gy, c);
					}
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>A wall's face at pixel (x, y) of a storey (gy its row in the whole atlas, so courses' shades differ from storey to storey).</summary>
		private static Color Face(Color wall, Bond bond, int x, int y, int gy, int salt)
		{
			switch (bond)
			{
				case Bond.Brick:
				{
					// Courses 4 pixels high (one of them mortar), bricks 4 long, every other course set over by half a brick.
					int course = gy / 4, shift = course % 2 == 0 ? 0 : 2;
					int brick = (x + shift) / 4;
					if (gy % 4 == 3 || (x + shift) % 4 == 0)
					{
						return Color.Lerp(wall, new Color(0.70f, 0.68f, 0.64f), 0.32f);
					}
					float g = Shade(course * 31 + brick, salt) * 0.10f;
					return new Color(wall.r + g, wall.g + g * 0.8f, wall.b + g * 0.7f);
				}
				case Bond.Stone:
				{
					// Courses 5 pixels high, blocks of 5 to 8 along, each its own shade.
					int course = gy / 5;
					int shift = (int)(Noise.Mix((ulong)course * 0x9E37UL + (ulong)salt) % 8);
					int block = (x + shift) / 6;
					if (gy % 5 == 4 || (x + shift) % 6 == 0)
					{
						return wall * 0.86f;
					}
					float g = Shade(course * 17 + block, salt) * 0.12f + Grain(x, gy, salt) * 0.6f;
					return new Color(wall.r + g, wall.g + g, wall.b + g);
				}
				default:
				{
					float g = Grain(x, gy, salt) * 1.2f;
					return new Color(wall.r + g, wall.g + g, wall.b + g);
				}
			}
		}

		/// <summary>A number from -0.5 to 0.5 for brick or block <paramref name="k"/>.</summary>
		private static float Shade(int k, int salt)
		{
			return (Noise.Mix((ulong)k * 0xBF58476DUL + (ulong)salt * 0x94D049BBUL) >> 40) / (float)(1UL << 24) - 0.5f;
		}

		/// <summary>Glass at pixel (x, y): dark, with a glint running up to the right.</summary>
		private static Color Pane(Color glass, Color shine, int x, int y)
		{
			return (x + 20 - y) % 7 == 0 ? shine : glass * (1f + (y % 20) * 0.012f);
		}

		private static Texture2D Planks(Color wood)
		{
			Texture2D t = New(8, 10);
			for (int y = 0; y < 10; y++)
			{
				for (int x = 0; x < 8; x++)
				{
					t.SetPixel(x, y, x % 4 == 0 ? wood * 0.75f : wood);
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>
		/// Plain tiles or slates, a bay square at two pixels to a unit, with mipmaps: courses 4 pixels high, each tile its own shade
		/// (by <paramref name="vary"/>), joints staggered course to course, a shadow under each course's lower edge.
		/// </summary>
		private static Texture2D Tiles(Color roof, float vary)
		{
			Texture2D t = New(16, 16, true);
			for (int y = 0; y < 16; y++)
			{
				for (int x = 0; x < 16; x++)
				{
					int course = y / 4, shift = course % 2 == 0 ? 0 : 2;
					int tile = (x + shift) / 4;
					float g = Shade(course * 13 + tile, (int)(roof.r * 1000f)) * vary * 2f;
					Color c = new Color(roof.r + g, roof.g + g, roof.b + g);
					if (y % 4 == 0)
					{
						c *= 0.70f;
					}
					else if ((x + shift) % 4 == 0)
					{
						c *= 0.86f;
					}
					else if (y % 4 == 3)
					{
						c *= 1.06f;
					}
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		/// <summary>Pantiles: rolls running down the slope (a lit crest, a shadowed trough), in courses with a shadow line, with mipmaps.</summary>
		private static Texture2D Pantiles(Color roof)
		{
			Texture2D t = New(16, 16, true);
			float[] roll = { 0.78f, 0.95f, 1.10f, 1.02f };
			for (int y = 0; y < 16; y++)
			{
				for (int x = 0; x < 16; x++)
				{
					float g = Shade((y / 4) * 7 + x / 4, 77) * 0.06f;
					Color c = new Color(roof.r + g, roof.g + g, roof.b + g) * roll[x % 4];
					if (y % 4 == 0)
					{
						c *= 0.74f;
					}
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		/// <summary>Thatch: straw running down the slope in streaks of gold and grey-brown, darker bands where each course's butts end, with mipmaps.</summary>
		private static Texture2D ThatchTexture()
		{
			Texture2D t = New(16, 16, true);
			Color straw = new Color(0.62f, 0.50f, 0.30f);
			for (int y = 0; y < 16; y++)
			{
				for (int x = 0; x < 16; x++)
				{
					float g = Shade(x * 5 + (y / 3), 91) * 0.14f + Grain(x, y, 5);
					Color c = new Color(straw.r + g, straw.g + g * 0.9f, straw.b + g * 0.7f);
					if (y % 8 == 0)
					{
						c *= 0.72f;
					}
					else if (y % 8 == 1)
					{
						c *= 0.86f;
					}
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		private static Texture2D Rows(Color roof)
		{
			// With mipmaps: a row a unit high breaks into moiré on a big roof seen from afar (a workshop's), as the cladding's ribs did.
			Texture2D t = New(8, 8, true);
			for (int y = 0; y < 8; y++)
			{
				for (int x = 0; x < 8; x++)
				{
					Color c = y % 2 == 0 ? roof * 0.82f : roof;
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		/// <summary>One bay of a pit garage (8 by 10 pixels): a roller door in slats, a white post at its side, a dark band at the top.</summary>
		private static Texture2D GarageDoors()
		{
			Texture2D t = New(8, 10, true);
			for (int y = 0; y < 10; y++)
			{
				for (int x = 0; x < 8; x++)
				{
					Color c = x == 0 ? new Color(0.90f, 0.90f, 0.88f) : y >= 8 ? new Color(0.20f, 0.22f, 0.26f) : y % 2 == 0 ? new Color(0.50f, 0.53f, 0.56f) : new Color(0.60f, 0.63f, 0.66f);
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		/// <summary>A stand's rows, as their walls show them (8 by 10 pixels a bay and storey): blue seats on a concrete step.</summary>
		private static Texture2D SeatRows()
		{
			Texture2D t = New(8, 10, true);
			for (int y = 0; y < 10; y++)
			{
				for (int x = 0; x < 8; x++)
				{
					Color c = y < 4 || x % 2 == 1 && y < 6 ? new Color(0.62f, 0.61f, 0.58f) : new Color(0.16f, 0.30f, 0.62f);
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		/// <summary>8 by 8 units of loose gravel at 4 pixels a unit: speckled stones, a few darker.</summary>
		private static Texture2D GravelTexture()
		{
			Texture2D t = New(32, 32, true);
			for (int y = 0; y < 32; y++)
			{
				for (int x = 0; x < 32; x++)
				{
					float g = Grain(x, y, 11) * 4f;
					bool stone = (Noise.Mix((ulong)(y * 32 + x) + 0x6A11UL) & 7) == 0;
					Color c = new Color(0.62f + g, 0.56f + g, 0.45f + g) * (stone ? 0.8f : 1f);
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply(true);
			return t;
		}

		/// <summary>A straw bale's side, a bale (8 units) across and a storey up: straw in streaks along it, two strings round it.</summary>
		private static Texture2D StrawTexture()
		{
			Texture2D t = New(16, 20);
			for (int y = 0; y < 20; y++)
			{
				for (int x = 0; x < 16; x++)
				{
					float g = ((int)(Noise.Mix((ulong)(y * 7919 + x / 3) + 0x57AAUL) >> 61) - 3.5f) * 0.03f;
					Color c = x == 4 || x == 11 ? new Color(0.55f, 0.45f, 0.22f) : new Color(0.84f + g, 0.72f + g, 0.38f + g);
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>An arch's banner, 8 units across and a storey up: chequered edges, a red band with white lettering between.</summary>
		private static Texture2D BannerTexture()
		{
			Texture2D t = New(16, 20);
			for (int y = 0; y < 20; y++)
			{
				for (int x = 0; x < 16; x++)
				{
					Color c;
					if (y < 2 || (y >= 10 && y < 12))
					{
						c = ((x / 2 + y) & 1) == 0 ? new Color(0.1f, 0.1f, 0.1f) : new Color(0.95f, 0.95f, 0.95f);
					}
					else if (y < 10)
					{
						bool text = y >= 4 && y <= 7 && x % 4 != 3 && (Noise.Mix((ulong)(y * 16 + x) + 0xBA77UL) & 3) != 0;
						c = text ? new Color(0.97f, 0.96f, 0.92f) : Brands[0];
					}
					else
					{
						c = new Color(0.12f, 0.12f, 0.14f);
					}
					c.a = 1f;
					t.SetPixel(x, y, c);
				}
			}
			t.Apply();
			return t;
		}

		/// <summary>Shoopz's red.</summary>
		private static readonly Color ShoopzColour = new Color(0.80f, 0.07f, 0.09f);

		/// <summary>The SHOOPZ sign's face: white capitals in the pixel font on Shoopz's red, a white line round the edge.</summary>
		private static Texture2D ShoopzLettering()
		{
			const string text = "SHOOPZ";
			int tw = Lettering.Width(text), w = tw + 12, h = 13;
			byte[] rgba = new byte[w * h * 4];
			Color32 red = ShoopzColour;
			for (int y = 0; y < h; y++)
			{
				for (int x = 0; x < w; x++)
				{
					bool edge = x == 0 || y == 0 || x == w - 1 || y == h - 1;
					int o = (y * w + x) * 4;
					rgba[o] = edge ? (byte)245 : red.r;
					rgba[o + 1] = edge ? (byte)245 : red.g;
					rgba[o + 2] = edge ? (byte)240 : red.b;
					rgba[o + 3] = 255;
				}
			}
			Lettering.Draw(rgba, w, h, true, (w - tw) / 2, 3, text, 1, 250, 250, 245);
			Texture2D t = New(w, h);
			t.wrapMode = TextureWrapMode.Clamp;
			Color32[] pixels = new Color32[w * h];
			for (int k = 0; k < pixels.Length; k++)
			{
				pixels[k] = new Color32(rgba[k * 4], rgba[k * 4 + 1], rgba[k * 4 + 2], 255);
			}
			t.SetPixels32(pixels);
			t.Apply();
			return t;
		}

		private static Texture2D Plain(Color c)
		{
			Texture2D t = New(4, 4);
			for (int y = 0; y < 4; y++)
			{
				for (int x = 0; x < 4; x++)
				{
					t.SetPixel(x, y, (x + y) % 3 == 0 ? c * 0.9f : c);
				}
			}
			t.Apply();
			return t;
		}
	}
}
