using System;
using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>One drawn road: a closed loop or an open connector, densely sampled in the ground plane.</summary>
	internal sealed class CourseLeg
	{
		internal readonly string Name;
		internal readonly bool Closed;
		internal readonly float[] X, Z, Arc;
		internal readonly float Length;

		internal CourseLeg(string name, bool closed, List<(float X, float Z)> points)
		{
			Name = name;
			Closed = closed;
			int count = points.Count + (closed ? 1 : 0);
			X = new float[count];
			Z = new float[count];
			Arc = new float[count];
			for (int i = 0; i < count; i++)
			{
				var (x, z) = points[i % points.Count];
				X[i] = x;
				Z[i] = z;
				if (i > 0)
				{
					float dx = x - X[i - 1], dz = z - Z[i - 1];
					Arc[i] = Arc[i - 1] + (float)Math.Sqrt(dx * dx + dz * dz);
				}
			}
			Length = Arc[count - 1];
		}

		/// <summary>Wrap a closed loop's distance and clamp an open one.</summary>
		internal float Wrap(float local)
		{
			if (!Closed)
			{
				return Math.Clamp(local, 0f, Length);
			}
			float wrapped = local - (float)Math.Floor(local / Length) * Length;
			return wrapped >= Length ? 0f : wrapped;
		}

		internal (float X, float Z) Point(float local)
		{
			float along = Wrap(local);
			int index = Array.BinarySearch(Arc, along);
			if (index >= 0)
			{
				return (X[index], Z[index]);
			}
			int next = ~index;
			int start = next - 1;
			float t = (along - Arc[start]) / (Arc[next] - Arc[start]);
			return (X[start] + (X[next] - X[start]) * t, Z[start] + (Z[next] - Z[start]) * t);
		}

		/// <summary>The nearest point to (x, z) on the samples between two local distances, unwrapped from <paramref name="from"/>.</summary>
		internal (float Local, float Error) Nearest(float x, float z, float from, float to)
		{
			float best = from, error = float.PositiveInfinity;
			float span = to - from;
			if (span <= 0f)
			{
				return (best, error);
			}
			float start = Wrap(from);
			int index = Math.Max(0, Array.BinarySearch(Arc, start) is int found && found >= 0 ? found : ~found - 1);
			float walked = Arc[index] - start;
			while (walked < span)
			{
				int next = index + 1;
				if (next >= Arc.Length)
				{
					if (!Closed)
					{
						break;
					}
					index = 0;
					continue;
				}
				float ax = X[index], az = Z[index];
				float sx = X[next] - ax, sz = Z[next] - az;
				float lengthSquared = sx * sx + sz * sz;
				float t = lengthSquared > 0f ? Math.Clamp(((x - ax) * sx + (z - az) * sz) / lengthSquared, 0f, 1f) : 0f;
				float ex = x - ax - sx * t, ez = z - az - sz * t;
				float candidate = ex * ex + ez * ez;
				float along = walked + t * (Arc[next] - Arc[index]);
				if (candidate < error && along >= 0f && along <= span)
				{
					error = candidate;
					best = from + along;
				}
				walked += Arc[next] - Arc[index];
				index = next;
			}
			return (best, error);
		}
	}

	/// <summary>
	/// The chase road as it is actually driven: a list of leg pieces that grows lap by lap. Distance is unrolled, so it only
	/// grows along the drive, and each loop adds another lap until the host's truck takes the exit after the phase clears.
	/// </summary>
	internal sealed class LoopCourse
	{
		/// <summary>The truck commits to a lap or the exit this far before a fork, after the pack can see which road it takes.</summary>
		internal const float CommitLead = 80f;
		private const float ProjectWindow = 1400f;
		private const float HintWeight = 0.08f;

		private struct Piece
		{
			internal int Leg;
			internal float From, Length, Start;
			internal bool Tentative;
		}

		internal readonly struct RewardTowRoute
		{
			internal readonly float PickupDistance;
			private readonly float merge, skippedDistance;

			internal RewardTowRoute(float pickupDistance, float merge = 0f, float skippedDistance = 0f)
			{
				this.PickupDistance = pickupDistance;
				this.merge = merge;
				this.skippedDistance = skippedDistance;
			}

			internal float RoadDistance(float distance) => distance < merge ? distance - skippedDistance : distance;
		}

		private readonly List<Piece> pieces = new List<Piece>();
		private readonly float[] zoneStarts = new float[6];
		private readonly bool[] openExits = new bool[4];
		private int loopIndex;

		internal static readonly int[] Loops = { CourseLayout.ArcticLoop, CourseLayout.PoleLoop, CourseLayout.VillageLoop, CourseLayout.LakeLoop };
		internal static readonly int[] Connectors = { CourseLayout.ArcticToPole, CourseLayout.PoleToVillage, CourseLayout.VillageToLake, CourseLayout.Exit };

		internal CourseLeg[] Legs => CourseLayout.Legs;

		/// <summary>Distance from the start stripe to the finish stripe, known once the last exit is taken.</summary>
		internal float Finish { get; private set; } = float.PositiveInfinity;

		/// <summary>Distance of the next undecided fork, or infinity once the exit to the finish is taken.</summary>
		internal float NextFork => pieces[pieces.Count - 1].Tentative ? pieces[pieces.Count - 1].Start : float.PositiveInfinity;

		internal int LapsCommitted { get; private set; }

		/// <summary>Every fork decided so far, in order (true: the exit). The room's host sends these so each machine drives the same road.</summary>
		internal IReadOnlyList<bool> Decisions => decisions;
		private readonly List<bool> decisions = new List<bool>();

		internal float Start => pieces[0].Start;
		internal float End => pieces[pieces.Count - 1].Start + pieces[pieces.Count - 1].Length;

		internal LoopCourse()
		{
			for (int i = 0; i < zoneStarts.Length; i++)
			{
				zoneStarts[i] = float.PositiveInfinity;
			}
			zoneStarts[(int)BossBrain.Zone.ArcticStart] = 0f;
			Add(CourseLayout.Start, 0f, Legs[CourseLayout.Start].Length, -CourseLayout.Staging);
			EnterLoop();
		}

		internal float ZoneStart(BossBrain.Zone zone) => zoneStarts[(int)zone];
		internal bool ExitOpen(int loop) => openExits[loop];

		/// <summary>Decide the next fork once the deciding car is close to it: another lap, or the exit after a cleared phase.</summary>
		internal bool Commit(float position, bool exit)
		{
			bool changed = false;
			while (pieces[pieces.Count - 1].Tentative && position >= NextFork - CommitLead)
			{
				Decide(exit);
				changed = true;
			}
			return changed;
		}

		/// <summary>
		/// Settles the next fork as the room's host did, whatever this machine's position (a follower replays the host's
		/// <see cref="Decisions"/>). False once the exit to the finish is taken.
		/// </summary>
		internal bool Decide(bool exit)
		{
			if (!pieces[pieces.Count - 1].Tentative)
			{
				return false;
			}
			Piece lap = pieces[pieces.Count - 1];
			pieces.RemoveAt(pieces.Count - 1);
			decisions.Add(exit);
			if (exit)
			{
				TakeExit();
			}
			else
			{
				lap.Tentative = false;
				pieces.Add(lap);
				LapsCommitted++;
				AddLap();
			}
			return true;
		}

		private void TakeExit()
		{
			int connector = Connectors[loopIndex];
			openExits[loopIndex] = true;
			float start = End;
			Add(connector, 0f, Legs[connector].Length, start);
			loopIndex++;
			if (connector == CourseLayout.VillageToLake)
			{
				zoneStarts[(int)BossBrain.Zone.Workshop] = start + CourseLayout.WorkshopZoneStart;
				zoneStarts[(int)BossBrain.Zone.Finale] = start + CourseLayout.HallLocal + WorkshopStageLayout.Exit;
			}
			if (connector == CourseLayout.Exit)
			{
				zoneStarts[(int)BossBrain.Zone.ArcticExit] = start;
				Finish = start + CourseLayout.FinishLocal;
				return;
			}
			EnterLoop();
		}

		private void EnterLoop()
		{
			int leg = Loops[loopIndex];
			float merge = CourseLayout.Merge(loopIndex);
			float start = End;
			Add(leg, merge, Legs[leg].Length - merge, start);
			if (loopIndex is 1 or 2)
			{
				BossBrain.Zone zone = loopIndex == 1 ? BossBrain.Zone.NorthPole : BossBrain.Zone.Village;
				zoneStarts[(int)zone] = start;
			}
			AddLap();
		}

		private void AddLap()
		{
			int leg = Loops[loopIndex];
			Add(leg, 0f, Legs[leg].Length, End, tentative: true);
		}

		private void Add(int leg, float from, float length, float start, bool tentative = false)
		{
			pieces.Add(new Piece { Leg = leg, From = from, Length = length, Start = start, Tentative = tentative });
		}

		private int PieceAt(float distance)
		{
			int low = 0, high = pieces.Count - 1;
			while (low < high)
			{
				int mid = (low + high + 1) / 2;
				if (pieces[mid].Start <= distance)
				{
					low = mid;
				}
				else
				{
					high = mid - 1;
				}
			}
			return low;
		}

		/// <summary>Keep the fork instruction visible through the shared approach where the two roads still overlap.</summary>
		internal bool TryFork(float distance, out int loop, out bool exit)
		{
			loop = -1;
			exit = false;
			int index = PieceAt(distance);
			if (index + 1 < pieces.Count && pieces[index + 1].Start - distance <= 200f)
			{
				index++;
			}
			Piece turn = pieces[index];
			if (index == 0 || distance - turn.Start > 340f || turn.From != 0f)
			{
				return false;
			}
			Piece previous = pieces[index - 1];
			loop = Array.IndexOf(Loops, previous.Leg);
			exit = turn.Leg != previous.Leg;
			return loop >= 0;
		}

		internal static bool ExitIsRight(int loop, float local)
		{
			CourseLeg lap = CourseLayout.Legs[Loops[loop]];
			var (x, z) = lap.Point(local);
			var (nextX, nextZ) = CourseLayout.Legs[Connectors[loop]].Point(local);
			var (startX, startZ) = lap.Point(0f);
			var (aheadX, aheadZ) = lap.Point(6f);
			return (nextX - x) * (aheadZ - startZ) - (nextZ - z) * (aheadX - startX) > 0f;
		}

		/// <summary>Place the barricade where there is room for both full road widths and a snow shoulder between them.</summary>
		internal static float ExitGateLocal(int loop, float halfWidth)
		{
			CourseLeg connector = CourseLayout.Legs[Connectors[loop]];
			CourseLeg lap = CourseLayout.Legs[Loops[loop]];
			float clearance = 2f * halfWidth + 16f;
			for (float local = 24f; local <= 600f; local += 4f)
			{
				var (x, z) = connector.Point(local);
				if (lap.Nearest(x, z, 0f, lap.Length).Error >= clearance * clearance)
				{
					return local;
				}
			}
			throw new InvalidOperationException("No clear barricade location on " + connector.Name);
		}

		/// <summary>The leg and its local distance at an unrolled distance, clamped to both ends of the drive.</summary>
		internal (int Leg, float Local) Locate(float distance)
		{
			Piece piece = pieces[PieceAt(distance)];
			float within = Math.Clamp(distance - piece.Start, 0f, piece.Length);
			if (piece.Leg == CourseLayout.Start && distance < piece.Start)
			{
				within = distance - piece.Start;
			}
			return (piece.Leg, piece.From + within);
		}

		/// <summary>Use the physical gap for a truck and car on the same loop, even if one has lapped the other.</summary>
		internal float FrontPassLead(float truck, float driver)
		{
			float lead = driver - truck;
			int leg = Locate(truck).Leg;
			if (!Legs[leg].Closed || Locate(driver).Leg != leg)
			{
				return lead;
			}
			float lap = Legs[leg].Length;
			return lead - (float)Math.Floor(lead / lap + 0.5f) * lap;
		}

		/// <summary>Compare unrolled progress so a later copy of the same loop cannot disguise a full-lap gap.</summary>
		internal bool NeedsCatchup(float truck, float driver)
		{
			int leg = Locate(truck).Leg;
			return Legs[leg].Closed && TowRules.NeedsCatchup(truck, driver, Legs[leg].Length);
		}

		/// <summary>Give each pickup a route to the next Arctic exit, including drivers still on the road from Toy Works.</summary>
		internal RewardTowRoute RewardTowFrom(float distance)
		{
			float exit = ZoneStart(BossBrain.Zone.ArcticExit);
			if (!float.IsFinite(exit))
			{
				return new RewardTowRoute(distance);
			}
			var (leg, local) = Locate(distance);
			if (leg == CourseLayout.LakeLoop)
			{
				return new RewardTowRoute(Unrolled(leg, local, exit));
			}
			if (leg == CourseLayout.VillageToLake)
			{
				float connectorRemaining = Legs[leg].Length - local;
				float finalMerge = exit - (Legs[CourseLayout.LakeLoop].Length - CourseLayout.Merge(3));
				float pickup = finalMerge - connectorRemaining;
				// Travel the real connector, then join Frozen Lake on the copy with the open exit.
				return new RewardTowRoute(pickup, finalMerge, pickup - distance);
			}
			return new RewardTowRoute(distance);
		}

		/// <summary>The point and unit direction at an unrolled distance. The staging straight extends behind the grid.</summary>
		internal (float X, float Z, float Fx, float Fz) Sample(float distance, RewardTowRoute tow = default)
		{
			var a = PointAt(tow.RoadDistance(distance - 3f));
			var b = PointAt(tow.RoadDistance(distance + 3f));
			var p = PointAt(tow.RoadDistance(distance));
			float fx = b.X - a.X, fz = b.Z - a.Z;
			float length = (float)Math.Sqrt(fx * fx + fz * fz);
			return length > 0f ? (p.X, p.Z, fx / length, fz / length) : (p.X, p.Z, 1f, 0f);
		}

		private const float CurveProbe = 10f;

		/// <summary>The road's radius of curvature here, from the heading a little before and after (infinite on a straight).</summary>
		internal float CornerRadius(float distance)
		{
			var a = Sample(distance - CurveProbe);
			var b = Sample(distance + CurveProbe);
			float cross = Math.Abs(a.Fx * b.Fz - a.Fz * b.Fx);
			float dot = a.Fx * b.Fx + a.Fz * b.Fz;
			// The turned angle from its sine and cosine without Atan2: good to a few percent up to a right angle over 20 units.
			float angle = dot > 0f ? cross * (1f + cross * cross / 6f) : (float)Math.PI - cross;
			return angle < 1e-4f ? float.PositiveInfinity : 2f * CurveProbe / angle;
		}

		private (float X, float Z) PointAt(float distance)
		{
			var (leg, local) = Locate(distance);
			CourseLeg road = Legs[leg];
			if (!road.Closed && local < 0f)
			{
				var (x0, z0) = road.Point(0f);
				var (x1, z1) = road.Point(10f);
				float scale = local / 10f;
				return (x0 + (x1 - x0) * scale, z0 + (z1 - z0) * scale);
			}
			return road.Point(local);
		}

		/// <summary>
		/// The unrolled distance of a point, picked near a hint. Loops repeat their geometry every lap and the Pole loop
		/// crosses itself, so the hint (the car's last distance, or the truck's) chooses the lap and the branch.
		/// </summary>
		internal float Project(float x, float z, float near)
		{
			if (float.IsNaN(near) || float.IsInfinity(near))
			{
				near = 0f;
			}
			near = Math.Clamp(near, Start, End);
			float low = near - ProjectWindow, high = near + ProjectWindow;
			float best = near, score = float.PositiveInfinity;
			for (int i = PieceAt(low); i < pieces.Count && pieces[i].Start <= high; i++)
			{
				Piece piece = pieces[i];
				float from = Math.Max(low, piece.Start), to = Math.Min(high, piece.Start + piece.Length);
				if (to <= from)
				{
					continue;
				}
				CourseLeg road = Legs[piece.Leg];
				var (local, error) = road.Nearest(x, z, piece.From + (from - piece.Start), piece.From + (to - piece.Start));
				float distance = piece.Start + (local - piece.From);
				float drift = (distance - near) * HintWeight;
				float candidate = error + drift * drift;
				if (candidate < score)
				{
					score = candidate;
					best = distance;
				}
			}
			// Behind the grid, keep extrapolating along the staging straight.
			Piece first = pieces[0];
			if (best <= first.Start + 0.01f)
			{
				CourseLeg start = Legs[first.Leg];
				var (x0, z0) = start.Point(0f);
				var (x1, z1) = start.Point(10f);
				float dx = (x1 - x0) / 10f, dz = (z1 - z0) / 10f;
				float behind = (x - x0) * dx + (z - z0) * dz;
				if (behind < 0f)
				{
					best = first.Start + behind;
				}
			}
			return best;
		}

		/// <summary>The unrolled distance of a fixed spot on a leg nearest a hint, or NaN while that leg is not on the drive.</summary>
		internal float Unrolled(int leg, float local, float near)
		{
			float best = float.NaN;
			foreach (Piece piece in pieces)
			{
				if (piece.Leg != leg)
				{
					continue;
				}
				CourseLeg road = Legs[leg];
				float within = road.Closed ? road.Wrap(local - piece.From) : local - piece.From;
				if (within < 0f || within > piece.Length)
				{
					continue;
				}
				float distance = piece.Start + within;
				if (float.IsNaN(best) || Math.Abs(distance - near) < Math.Abs(best - near))
				{
					best = distance;
				}
			}
			return best;
		}
	}
}
