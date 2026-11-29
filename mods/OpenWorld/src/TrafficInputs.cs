using System;
using System.Collections.Generic;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// Part of <see cref="TrafficLive"/>: every change the game makes to the traffic from outside (the rework's phase 6, <c>docs/TRAFFIC_REWORK.md</c>
	/// §4 Rooms) goes through one queue and is applied at the start of the next step, in the order it was made: a body taken or given back, a
	/// car lost from the micro or from its day, a car held still or let go, let go by its body, its body taken, a way's clock wound back, the
	/// debug skip, and the physics cars' readings (the last one before the step counts). So the simulation changes only at its steps, from
	/// a list of inputs: what a room's host will gather into each step's bundle and every machine apply alike. Until then the queue is this
	/// machine's own (not <see cref="TrafficState"/>'s).
	///
	/// <para>A change's result is known only after the step it is applied at: <see cref="TakeBody"/> may still find no micro car then (the car
	/// parked or handed to the meso in the meantime), and the game waits to see (<see cref="Taking"/>; a body whose take came to nothing is let
	/// go as one whose car parked). The few things the game asks between a change and its step see it as made: a car being lost is drawn
	/// nowhere (<see cref="Losing"/>), a car held is drawn where it was held (<see cref="Pose"/>), held is held (<see cref="Frozen"/>), a way's
	/// clock wound back is wound back (<see cref="WayOf"/>), and the skip asked for is asked (<see cref="SkipAsked"/>).</para>
	///
	/// <para>Each step applies one <see cref="Bundle"/>: every machine's <see cref="Inputs"/> for it (its player's place and car, its loose
	/// cars' bodies, its changes and readings), in the bundle's order. Alone it is this machine's queue, made at the step; in a room it is the
	/// host's (<see cref="TrafficRoom"/>, through <see cref="Source"/>), the same on every machine, so every machine runs the same steps. Who
	/// drives each physics car's body is part of the simulation (<see cref="DriverOf"/>): a take of a car another machine's body drives is
	/// dropped, so the first in a step wins everywhere, and only its driver's readings and give-back count.</para>
	/// No Unity types.
	/// </summary>
	internal sealed partial class TrafficLive
	{
		/// <summary>What a change from the game does.</summary>
		internal enum Input : byte
		{
			/// <summary>The car driven by a body from its reading (<see cref="Micro.TakeBody"/>); <see cref="Change.Flag"/>: from aside.</summary>
			Take,
			/// <summary>Its body let go at (x, z) (<see cref="Micro.GiveBody"/>).</summary>
			Give,
			/// <summary>A micro car leaves the day where its body is (<see cref="Micro.LoseCar"/>: wrecked, its body gone).</summary>
			LoseMicro,
			/// <summary>The car leaves the day from wherever it is (the contact physics).</summary>
			LoseCar,
			/// <summary>Held still (<see cref="Change.Flag"/>) where it is drawn at <see cref="Change.At"/>, or let go.</summary>
			Freeze,
			/// <summary>A held car let go to drive off by its body.</summary>
			LetGoByBody,
			/// <summary>Its body taken (or given up): no longer waiting to be taken by it.</summary>
			TookBody,
			/// <summary>Its way's clock held back <see cref="Change.Seconds"/>.</summary>
			WindBack,
			/// <summary>The debug skip: the day moved <see cref="Change.Seconds"/> on.</summary>
			Skip,
			/// <summary>The room's host: machine <see cref="Change.Who"/> left; every body it drove is let go, every car it held let go on.</summary>
			Left,
			/// <summary>Its driver hands its body to machine <see cref="Change.Who"/>, whose player is clearly nearer it (<see cref="HandTo"/>).</summary>
			Hand,
		}

		/// <summary>One change from the game: what, to which car, and what it carries.</summary>
		internal struct Change
		{
			public Input What;
			public int Car;
			public bool Flag;
			public double X, Z, Seconds, At;
			public Micro.Reading Reading;
			public ulong Who;
		}

		/// <summary>A physics car's reading for a step.</summary>
		internal struct CarRead
		{
			public int Car;
			public Micro.Reading R;
		}

		/// <summary>
		/// One machine's inputs for one step: its player's car (where, and as a body the drivers see), the bodies of its loose cars lying on the
		/// roads, the changes it made, in order, and its physics cars' latest readings.
		/// </summary>
		internal sealed class Inputs
		{
			public ulong From;
			public bool HasPlayer, HasBody;
			public double PX, PZ;
			public Micro.Body Body;
			public readonly List<Micro.Body> Others = new List<Micro.Body>();
			public readonly List<Change> Changes = new List<Change>();
			public readonly List<CarRead> Reads = new List<CarRead>();
		}

		/// <summary>What one step applies: every machine's inputs, in this order (alone, this machine's only).</summary>
		internal sealed class Bundle
		{
			public long Step;
			public readonly List<Inputs> Machines = new List<Inputs>();
		}

		/// <summary>This machine's id among the room's (alone, <see cref="Alone"/>): whose changes are its own.</summary>
		internal const ulong Alone = 1;
		[NonSerialized] internal ulong Local = Alone;

		/// <summary>
		/// In a room, the bundle for step n (null until the host's has come: the simulation waits). Alone (null), each step's bundle is this
		/// machine's queue.
		/// </summary>
		[NonSerialized] internal Func<long, Bundle> Source;

		/// <summary>In a room, this machine is the host: its clock sets the steps' pace and <see cref="Source"/> closes each bundle as it is due.</summary>
		[NonSerialized] internal bool Leads;

		/// <summary>Steps run since the build's (the bundles' numbers).</summary>
		internal long Steps;

		/// <summary>The inputs the last step applied: the players and bodies the micro's drivers see (<see cref="Micro.Move"/>).</summary>
		private List<Inputs> stepIn = new List<Inputs>();

		/// <summary>Per car, the machine whose body drives it (while it has one: <see cref="DriverOf"/>) and the machine that holds it still.</summary>
		private ulong[] bodyBy, frozenBy;

		/// <summary>The changes made since the last step, in order, and the physics cars' latest readings (one a car, in the order first read).</summary>
		[NonSerialized] private readonly List<Change> inputs = new List<Change>();
		[NonSerialized] private readonly List<CarRead> readsIn = new List<CarRead>();

		/// <summary>
		/// Per car, what is queued for it, so the game's questions before the step see its changes as made: takes and losses pending, the hold
		/// asked for (0 none, 1 held, -1 let go) and when, the seconds its way's clock is wound back.
		/// </summary>
		[NonSerialized] private int[] pendTake, pendLose, pendHand, pendGive;
		[NonSerialized] private sbyte[] pendFreeze;
		[NonSerialized] private double[] pendFreezeAt, pendWind;
		[NonSerialized] private double pendSkip;

		/// <summary>How many changes this machine's game made since its inputs last went (a room sends them at once).</summary>
		internal int ChangesQueued => inputs.Count;

		/// <summary>How many changes wait for the next step (trafficsim: run on until they are applied).</summary>
		internal int Pending => inputs.Count + readsIn.Count;

		private void EnsurePending()
		{
			if (pendTake == null)
			{
				int n = M.Cars.Length;
				pendTake = new int[n];
				pendLose = new int[n];
				pendHand = new int[n];
				pendGive = new int[n];
				pendFreeze = new sbyte[n];
				pendFreezeAt = new double[n];
				pendWind = new double[n];
			}
		}

		private void Queue(Change c)
		{
			EnsurePending();
			inputs.Add(c);
			switch (c.What)
			{
				case Input.Take:
					pendTake[c.Car]++;
					break;
				case Input.LoseMicro:
				case Input.LoseCar:
					pendLose[c.Car]++;
					break;
				case Input.Freeze:
					pendFreeze[c.Car] = (sbyte)(c.Flag ? 1 : -1);
					pendFreezeAt[c.Car] = c.At;
					break;
				case Input.LetGoByBody:
					pendFreeze[c.Car] = -1;
					break;
				case Input.Hand:
					pendHand[c.Car]++;
					break;
				case Input.Give:
					pendGive[c.Car]++;
					break;
				case Input.WindBack:
					pendWind[c.Car] += c.Seconds;
					break;
				case Input.Skip:
					pendSkip += c.Seconds;
					break;
			}
		}

		/// <summary>Car <paramref name="i"/> to be driven by a body from reading <paramref name="r"/> at the next step (<see cref="Micro.TakeBody"/>); see <see cref="Taking"/>.</summary>
		internal void TakeBody(int i, Micro.Reading r, bool fromAside = false)
		{
			Queue(new Change { What = Input.Take, Car = i, Reading = r, Flag = fromAside });
		}

		/// <summary>Car <paramref name="i"/>'s body read now (each frame, before the simulation steps; the last before a step counts).</summary>
		internal void Read(int i, Micro.Reading r)
		{
			for (int k = 0; k < readsIn.Count; k++)
			{
				if (readsIn[k].Car == i)
				{
					readsIn[k] = new CarRead { Car = i, R = r };
					return;
				}
			}
			readsIn.Add(new CarRead { Car = i, R = r });
		}

		/// <summary>Car <paramref name="i"/>'s body let go at world (<paramref name="x"/>, <paramref name="z"/>) at the next step (<see cref="Micro.GiveBody"/>).</summary>
		internal void GiveBody(int i, double x, double z)
		{
			Queue(new Change { What = Input.Give, Car = i, X = x, Z = z });
		}

		/// <summary>
		/// Car <paramref name="i"/>'s body, which this machine drives, handed to machine <paramref name="to"/> at the next step (its player clearly
		/// nearer, <see cref="HandTo"/>): this machine drives it on until then (<see cref="Handing"/>), the other from then (its body made where
		/// the car is). Dropped at the step if this machine no longer drives it or <paramref name="to"/> has no player in the step.
		/// </summary>
		internal void HandBody(int i, ulong to)
		{
			Queue(new Change { What = Input.Hand, Car = i, Who = to });
		}

		/// <summary>Micro car <paramref name="i"/> leaves the day where its body is, at the next step (<see cref="Micro.LoseCar"/>).</summary>
		internal void LoseMicro(int i)
		{
			Queue(new Change { What = Input.LoseMicro, Car = i });
		}

		/// <summary>Car <paramref name="i"/> leaves the day from wherever it is, at the next step (<see cref="DoLoseCar"/>).</summary>
		internal void LoseCar(int i)
		{
			Queue(new Change { What = Input.LoseCar, Car = i });
		}

		/// <summary>
		/// Holds car <paramref name="i"/> still where it is drawn at day second <paramref name="now"/> (<paramref name="on"/>), or lets it go on,
		/// from the next step (<see cref="DoFreeze"/>); drawn held from now.
		/// </summary>
		internal void Freeze(int i, bool on, double now = double.NaN)
		{
			Queue(new Change { What = Input.Freeze, Car = i, Flag = on, At = now });
		}

		/// <summary>Held car <paramref name="i"/> let go to drive off by its body, at the next step (<see cref="DoLetGoByBody"/>).</summary>
		internal void LetGoByBody(int i)
		{
			Queue(new Change { What = Input.LetGoByBody, Car = i });
		}

		/// <summary>Car <paramref name="i"/>'s body taken (or given up), at the next step (<see cref="DoTookBody"/>).</summary>
		internal void TookBody(int i)
		{
			Queue(new Change { What = Input.TookBody, Car = i });
		}

		/// <summary>Car <paramref name="i"/>'s way's clock held back <paramref name="seconds"/> at the next step (<see cref="DoWindBack"/>); <see cref="WayOf"/> counts it at once.</summary>
		internal void WindBack(int i, double seconds)
		{
			if (seconds > 0.0)
			{
				Queue(new Change { What = Input.WindBack, Car = i, Seconds = seconds });
			}
		}

		/// <summary>The debug skip: the day moved <paramref name="seconds"/> on from the next step (<see cref="DoSkip"/>).</summary>
		internal void SkipAhead(double seconds)
		{
			if (seconds > 0.0)
			{
				Queue(new Change { What = Input.Skip, Seconds = seconds });
			}
		}

		/// <summary>The skip asked for so far, applied or not (what the game compares the sky's with).</summary>
		internal double SkipAsked => Skip + pendSkip;

		/// <summary>Whether a take of car <paramref name="i"/>'s body waits for the next step: the game keeps its body and waits to see.</summary>
		internal bool Taking(int i)
		{
			return pendTake != null && pendTake[i] > 0;
		}

		/// <summary>Whether this machine has let car <paramref name="i"/>'s body go and waits for the step.</summary>
		internal bool Giving(int i)
		{
			return pendGive != null && pendGive[i] > 0;
		}

		/// <summary>Whether this machine has handed car <paramref name="i"/>'s body on and waits for the step (it drives it on meanwhile).</summary>
		internal bool Handing(int i)
		{
			return pendHand != null && pendHand[i] > 0;
		}

		/// <summary>Whether car <paramref name="i"/> is to leave the day at the next step (drawn nowhere meanwhile).</summary>
		internal bool Losing(int i)
		{
			return pendLose != null && pendLose[i] > 0;
		}

		/// <summary>The machine whose body drives car <paramref name="i"/> (0: none).</summary>
		internal ulong DriverOf(int i)
		{
			return Mi.HasBody(i) ? bodyBy[i] : 0UL;
		}

		/// <summary>Whether this machine drives car <paramref name="i"/>'s body, or waits to see whether its take of it counts.</summary>
		internal bool DrivenHere(int i)
		{
			return Taking(i) || DriverOf(i) == Local;
		}

		/// <summary>The machine that holds car <paramref name="i"/> still (0: none).</summary>
		internal ulong HolderOf(int i)
		{
			return frozen[i] ? frozenBy[i] : 0UL;
		}

		/// <summary>
		/// The machine whose body car <paramref name="i"/>'s lies loose as, out of its day (its body drove it or held it as it left the day, and
		/// it lies where it ended up on that machine): 0 if the car is still in its day.
		/// </summary>
		internal ulong LooseBy(int i)
		{
			return M.Cars[i].Mode == Meso.Mode.Gone ? bodyBy[i] : 0UL;
		}

		/// <summary>
		/// Whether machine <paramref name="from"/> has car <paramref name="i"/>'s body (drives it, holds it still or has it lying loose): its
		/// states are what another machine draws the car from (a stand-in, <see cref="TrafficRoom.State"/>).
		/// </summary>
		internal bool HasBodyOf(int i, ulong from)
		{
			return from != 0UL && (DriverOf(i) == from || HolderOf(i) == from || LooseBy(i) == from);
		}

		/// <summary>A car this far from its driver's player (units, about 36 m) is handed to a player under half as far (<see cref="HandTo"/>).</summary>
		internal const double HandClose = 120.0;

		/// <summary>Physics cars are made within this of a player (units): a car past it from its driver goes to a player within it (<see cref="HandTo"/>).</summary>
		internal const double HandReach = 300.0;

		/// <summary>Where machine <paramref name="who"/>'s player was in the step last applied (false: it had none).</summary>
		internal bool PlayerIn(ulong who, out double x, out double z)
		{
			foreach (Inputs m in stepIn)
			{
				if (m.From == who && m.HasPlayer)
				{
					x = m.PX;
					z = m.PZ;
					return true;
				}
			}
			x = z = 0.0;
			return false;
		}

		/// <summary>
		/// The machine whose player is nearest (<paramref name="x"/>, <paramref name="z"/>) in the step last applied (the lower id at the same
		/// distance), 0 if none had a player. Every machine works it out alike from the bundle, so the one that should drive a car is the one
		/// that takes it (only its player's ground is loaded round it).
		/// </summary>
		internal ulong NearestMachine(double x, double z)
		{
			ulong best = 0UL;
			double bd = double.MaxValue;
			foreach (Inputs m in stepIn)
			{
				if (!m.HasPlayer)
				{
					continue;
				}
				double d = (m.PX - x) * (m.PX - x) + (m.PZ - z) * (m.PZ - z);
				if (d < bd || (d == bd && m.From < best))
				{
					bd = d;
					best = m.From;
				}
			}
			return best;
		}

		/// <summary>Whether this machine's player is the nearest to (<paramref name="x"/>, <paramref name="z"/>), or none is known (alone, before the first step).</summary>
		internal bool NearestHere(double x, double z)
		{
			ulong n = NearestMachine(x, z);
			return n == 0UL || n == Local;
		}

		/// <summary>Whether any player of the step last applied (this machine's among them) is within <paramref name="reach"/> of (<paramref name="x"/>, <paramref name="z"/>).</summary>
		internal bool AnyPlayerWithin(double x, double z, double reach)
		{
			foreach (Inputs m in stepIn)
			{
				if (m.HasPlayer && (m.PX - x) * (m.PX - x) + (m.PZ - z) * (m.PZ - z) <= reach * reach)
				{
					return true;
				}
			}
			return HasPlayer && (PlayerX - x) * (PlayerX - x) + (PlayerZ - z) * (PlayerZ - z) <= reach * reach;
		}

		/// <summary>
		/// Whether another machine's player of the step last applied is within <paramref name="reach"/> of (<paramref name="x"/>,
		/// <paramref name="z"/>): a body's states go out only then (no machine past it draws a stand-in of it). False alone.
		/// </summary>
		internal bool OtherPlayerWithin(double x, double z, double reach)
		{
			foreach (Inputs m in stepIn)
			{
				if (m.From != Local && m.HasPlayer && (m.PX - x) * (m.PX - x) + (m.PZ - z) * (m.PZ - z) <= reach * reach)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// For car <paramref name="i"/>, which this machine drives, at (<paramref name="x"/>, <paramref name="z"/>): the machine to hand its body to
		/// (0: keep it). Another player within <see cref="HandReach"/> of it when this one is past it, or one under half as far when this one is
		/// more than <see cref="HandClose"/> away (the old room's rule): loose, so a car isn't handed back and forth (hits don't need the hitter
		/// to drive). From the step last applied, so every machine would say the same.
		/// </summary>
		internal ulong HandTo(int i, double x, double z)
		{
			if (DriverOf(i) != Local || !PlayerIn(Local, out double mx, out double mz))
			{
				return 0UL;
			}
			double mine = Math.Sqrt((mx - x) * (mx - x) + (mz - z) * (mz - z));
			ulong best = 0UL;
			double bd = double.MaxValue;
			foreach (Inputs m in stepIn)
			{
				if (m.From == Local || !m.HasPlayer)
				{
					continue;
				}
				double d = Math.Sqrt((m.PX - x) * (m.PX - x) + (m.PZ - z) * (m.PZ - z));
				if (d < bd || (d == bd && m.From < best))
				{
					bd = d;
					best = m.From;
				}
			}
			if (best == 0UL)
			{
				return 0UL;
			}
			return (mine > HandReach && bd < HandReach) || (mine > HandClose && bd < mine * 0.5) ? best : 0UL;
		}

		/// <summary>
		/// This machine's inputs for the next step, the queue emptied into them: alone, the step's bundle; in a room, what is sent to the host.
		/// The changes stay pending here (<see cref="Taking"/> and the rest) until a bundle brings them back.
		/// </summary>
		/// <param name="reads">With the physics cars' readings (else they wait for the next: a room sends them once a bundle, only the newest counts).</param>
		internal Inputs TakeOutgoing(bool reads = true)
		{
			Inputs o = new Inputs { From = Local, HasPlayer = HasPlayer, PX = PlayerX, PZ = PlayerZ, HasBody = HasBody, Body = PlayerBody };
			o.Others.AddRange(OtherBodies);
			o.Changes.AddRange(inputs);
			inputs.Clear();
			if (reads)
			{
				o.Reads.AddRange(readsIn);
				readsIn.Clear();
			}
			return o;
		}

		/// <summary>Whether physics cars' readings wait to be sent.</summary>
		internal bool ReadsQueued => readsIn.Count > 0;

		/// <summary>The players and bodies the micro's drivers see this step, from the bundle applied (every machine's).</summary>
		private void MoveFromInputs(Micro mi)
		{
			mi.PX.Clear();
			mi.PZ.Clear();
			mi.Bodies.Clear();
			foreach (Inputs m in stepIn)
			{
				if (m.HasPlayer)
				{
					mi.PX.Add(m.PX);
					mi.PZ.Add(m.PZ);
				}
			}
			foreach (Inputs m in stepIn)
			{
				if (m.HasBody)
				{
					mi.Bodies.Add(m.Body);
				}
			}
			foreach (Inputs m in stepIn)
			{
				mi.Bodies.AddRange(m.Others);
			}
			ManoeuvreBodies(mi);
		}

		/// <summary>
		/// Bundle <paramref name="b"/> applied at the start of a step: every machine's changes, machine by machine in the bundle's order, then
		/// the readings; this machine's own no longer pending.
		/// </summary>
		private void ApplyInputs(Bundle b)
		{
			EnsurePending();
			stepIn = b.Machines;
			bool any = false;
			foreach (Inputs m in b.Machines)
			{
				bool mine = m.From == Local;
				foreach (Change c in m.Changes)
				{
					Apply(m.From, mine, c);
					any |= mine;
				}
			}
			if (any)
			{
				foreach (Inputs m in b.Machines)
				{
					if (m.From != Local)
					{
						continue;
					}
					foreach (Change c in m.Changes)
					{
						if (c.What == Input.Freeze || c.What == Input.LetGoByBody)
						{
							pendFreeze[c.Car] = 0;
							pendFreezeAt[c.Car] = double.NaN;
						}
						if (c.What == Input.WindBack)
						{
							pendWind[c.Car] = 0.0;
						}
					}
				}
				pendSkip = 0.0;
			}
			foreach (Inputs m in b.Machines)
			{
				foreach (CarRead r in m.Reads)
				{
					// Only its driver's readings count (another's may come in the step its take lost).
					if (r.Car >= 0 && r.Car < bodyBy.Length && DriverOf(r.Car) == m.From)
					{
						Mi.Read(r.Car, r.R);
					}
				}
			}
		}

		/// <summary>One change from machine <paramref name="from"/> (<paramref name="mine"/>: this one's, pending here).</summary>
		private void Apply(ulong from, bool mine, Change c)
		{
			int i = c.Car;
			if (c.What == Input.Left)
			{
				DoLeft(c.Who);
				return;
			}
			if (c.What == Input.Skip)
			{
				if (mine)
				{
					pendSkip -= c.Seconds;
				}
				DoSkip(c.Seconds);
				return;
			}
			if (i < 0 || i >= bodyBy.Length)
			{
				return;
			}
			switch (c.What)
			{
				case Input.Take:
					if (mine && pendTake[i] > 0)
					{
						pendTake[i]--;
					}
					// The first take in a step wins: a car another machine's body drives stays its.
					if (Mi.HasBody(i) && bodyBy[i] != from)
					{
						break;
					}
					if (Mi.TakeBody(i, c.Reading, c.Flag))
					{
						bodyBy[i] = from;
					}
					break;
				case Input.Give:
					if (mine && pendGive[i] > 0)
					{
						pendGive[i]--;
					}
					if (DriverOf(i) == from)
					{
						Mi.GiveBody(i, c.X, c.Z);
					}
					break;
				case Input.Hand:
					if (mine && pendHand[i] > 0)
					{
						pendHand[i]--;
					}
					// Only its driver hands it on, and only to a machine with a player in this step (one gone isn't).
					if (DriverOf(i) == from && c.Who != from && PlayerIn(c.Who, out _, out _))
					{
						bodyBy[i] = c.Who;
					}
					break;
				case Input.LoseMicro:
					if (mine && pendLose[i] > 0)
					{
						pendLose[i]--;
					}
					if (Mi.Agents[i] != null && (!Mi.HasBody(i) || bodyBy[i] == from))
					{
						Mi.LoseCar(i);
						LostBy(i, from);
					}
					break;
				case Input.LoseCar:
					if (mine && pendLose[i] > 0)
					{
						pendLose[i]--;
					}
					DoLoseCar(i);
					LostBy(i, from);
					break;
				case Input.Freeze:
					if (c.Flag && !frozen[i])
					{
						frozenBy[i] = from;
					}
					DoFreeze(i, c.Flag, c.At);
					break;
				case Input.LetGoByBody:
					DoLetGoByBody(i);
					break;
				case Input.TookBody:
					DoTookBody(i);
					break;
				case Input.WindBack:
					if (mine)
					{
						pendWind[i] -= c.Seconds;
					}
					DoWindBack(i, c.Seconds);
					break;
			}
		}

		/// <summary>Car <paramref name="i"/>, out of its day by machine <paramref name="from"/>'s change: its body lies loose there (<see cref="LooseBy"/>).</summary>
		private void LostBy(int i, ulong from)
		{
			if (M.Cars[i].Mode == Meso.Mode.Gone)
			{
				bodyBy[i] = from;
			}
		}

		/// <summary>
		/// Machine <paramref name="who"/> left the room: every body it drove let go where it was last read (the car drives on as the others do),
		/// every car it held still let go on (no one is left to knock it).
		/// </summary>
		private void DoLeft(ulong who)
		{
			if (who == 0UL)
			{
				return;
			}
			for (int i = 0; i < bodyBy.Length; i++)
			{
				if (DriverOf(i) == who && Mi.BodyReading(i, out Micro.Reading r))
				{
					Mi.GiveBody(i, r.X, r.Z);
				}
				if (frozen[i] && frozenBy[i] == who)
				{
					DoFreeze(i, false, double.NaN);
				}
			}
		}

		/// <summary>
		/// A hash of the simulation's state now, cheap enough for every few seconds (the room's out-of-step check): the clock, the steps, every
		/// car's pose and what it is doing, and who drives and holds each.
		/// </summary>
		internal ulong Hash()
		{
			ulong h = 14695981039346656037UL;
			void Mix(ulong v)
			{
				h ^= v;
				h *= 1099511628211UL;
			}
			Mix((ulong)BitConverter.DoubleToInt64Bits(M.Now));
			Mix((ulong)Steps);
			Mix((ulong)BitConverter.DoubleToInt64Bits(Skip));
			for (int i = 0; i < x1.Length; i++)
			{
				Mix((ulong)BitConverter.DoubleToInt64Bits(x1[i]));
				Mix((ulong)BitConverter.DoubleToInt64Bits(z1[i]));
				Mix((ulong)BitConverter.DoubleToInt64Bits(hx1[i]));
				Mix(k1[i]);
				Mix(DriverOf(i));
				Mix(HolderOf(i));
			}
			return h;
		}
	}
}
