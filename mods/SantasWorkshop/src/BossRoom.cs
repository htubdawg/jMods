using System;
using System.Collections.Generic;
using System.IO;

namespace HalfGripSantasWorkshop
{
	/// <summary>What the room's host sends of its chase: enough for another machine to show the same truck, phase and health.</summary>
	internal struct BossSnapshot
	{
		/// <summary>The host's race clock when it was taken (<c>TrackManager.TimeSinceRaceStart</c>, which the Multiplayer mod keeps shared).</summary>
		public float Clock;
		public float Distance, Speed, Acceleration, Health, CombatTime, Door, ConfigScale;
		public BossBrain.State Phase;
		public BossBrain.Zone Zone;
		public int FieldCars;
		public bool TruckGone;
		public float RoofCoverAge, FinaleAge, FinaleDistance, CrashAge;
		public ResupplyWave[] ResupplyWaves;
		public TruckWreck Wreck;
		public TruckIcePoint[] TruckIce;
		/// <summary>The host's fork decisions so far, in order (true: the exit), so every machine unrolls the same road.</summary>
		public bool[] Decisions;
		/// <summary>
		/// The front-pass ram (owner: one ram attempt on whoever passes the truck): its number, whom it is aimed at (a room peer id),
		/// whether it is on, and the lane the truck swerves into, so every machine draws the same swerve and the target's own machine
		/// runs the frost and the brakes on its car.
		/// </summary>
		public int RamSeq;
		public ulong RamTarget;
		public bool RamActive;
		public float RamLane;
		public float RamAge;
		/// <summary>The simulated trailer's orientation relative to its tractor at the shared kingpin.</summary>
		public float HitchPitch, HitchYaw, HitchRoll;
		public PhaseTow Tow;
		public GiftSpill[] Gifts;
	}

	/// <summary>One host sample at the rear of the trailer. Adjacent samples form the ice strip.</summary>
	internal readonly struct TruckIcePoint
	{
		internal readonly float At, X, Z, RightX, RightZ, HalfWidth;

		internal TruckIcePoint(float at, float x, float z, float rightX, float rightZ, float halfWidth)
		{
			At = at;
			X = x;
			Z = z;
			RightX = rightX;
			RightZ = rightZ;
			HalfWidth = halfWidth;
		}
	}

	/// <summary>The host's trigger time and the pieces the truck has cleared from one gift spill.</summary>
	internal readonly struct GiftSpill
	{
		internal readonly byte Index, Cleared;
		internal readonly float Start;

		internal GiftSpill(byte index, float start, byte cleared)
		{
			Index = index;
			Start = start;
			Cleared = cleared;
		}
	}

	/// <summary>The host assigns human grid slots and sets one shared release time when the truck is clear.</summary>
	internal struct PhaseTow
	{
		internal BossBrain.Zone Destination;
		internal float TruckStart, TruckReady, Release, Begin, PackStart, CruiseTime;
		internal int Lifts;
		internal ulong[] Drivers;
		internal TowRules.FlightPickup?[] Pickups;

		internal bool Active(float clock) => Drivers != null && (Release == 0f || clock < Release);

		internal float FlightTime => Math.Max(TowRules.AirCruiseTime(0f), CruiseTime);

		internal float AirProgress(float clock) => TowRules.AirProgress(Release, clock, Begin, FlightTime);

		internal void ScheduleLanding(float truck, float clock, bool gridClear)
		{
			if (Release == 0f && truck >= TruckReady && gridClear)
			{
				Release = Math.Max(clock, Begin + FlightTime) + TowRules.AirReleaseLead;
			}
		}
	}

	/// <summary>An attack as the host started it: what, when (race clock) and at whom (that car's place on the road then).</summary>
	internal struct AttackCue
	{
		public int Seq;
		public BossBrain.Throw Kind, SecondBarrel;
		public bool Truck;
		public float Start, TargetDistance, TargetSpeed, TargetLateral;
		public float WallDistance;
		public ulong TargetPeer;
	}

	/// <summary>
	/// The Yeti fight in a room: the host is the authority on the boss (health, phase, attacks, the truck's place, barrels), the
	/// pattern of Open World's <c>DeerRoom</c> (OpenWorld/src/DeerRoom.cs at 008ce305da0c8991e85a5bee0bd0cc6b51bfc48e): the other
	/// machines send the host claims (hits, gift stacks, an ammo barrel taken) and the host settles them and tells everybody.
	/// A machine that builds its chase late says Hello and gets the whole state back. Owner (2026-12-04): no one joins mid-race, so
	/// only loading differences are covered.
	///
	/// The host sends a <see cref="BossSnapshot"/> ten times a second (unreliable: a lost one is replaced by the next) and each
	/// attack once as it starts (reliable). Wind-ups, releases and lane warnings follow from the attack and the shared race clock.
	///
	/// This file only reads and writes the messages and holds them between the network's thread and the chase (no Unity types:
	/// <c>tools/bosssim</c> replays a host and a follower through it).
	/// </summary>
	internal static class BossRoom
	{
		/// <summary>
		/// Who holds the room's barrel (simulates its body and sends its states), the pattern of Open World's physics cars in a room: the
		/// host holds it from the throw, and a machine whose car is about to touch it takes it a moment before (Open World's contact
		/// physics), so every car meets a real body. Takes are claims the host settles, first come (Open World's <c>DeerRoom</c>): a claim
		/// on take number N wins if the host has seen N takes; a claim that came second is dropped and its machine follows the winner.
		/// </summary>
		internal sealed class BarrelHold
		{
			internal int Seq = -1, Takes;
			internal ulong Holder;
			private bool burstSettled;

			/// <summary>A new barrel, held by the host.</summary>
			internal void Begin(int seq, ulong host)
			{
				Seq = seq;
				Takes = 0;
				Holder = host;
				burstSettled = false;
			}

			/// <summary>The host: machine <paramref name="who"/> claims take <paramref name="take"/>. True if it wins (then send <see cref="Holder(int, int, ulong)"/>).</summary>
			internal bool Settle(int seq, int take, ulong who)
			{
				if (burstSettled || seq != Seq || take != Takes)
				{
					return false;
				}
				Takes = (take + 1) & 0xFF;
				Holder = who;
				return true;
			}

			/// <summary>Only the host settles a burst, for the current barrel and the current physics owner.</summary>
			internal bool TryBurst(int seq, int take, ulong who)
			{
				if (burstSettled || seq != Seq || take != Takes || who != Holder)
				{
					return false;
				}
				burstSettled = true;
				return true;
			}

			/// <summary>The host's word on who holds it (newer than what this machine has, or its own provisional take, is replaced).</summary>
			internal bool Apply(int seq, int take, ulong who)
			{
				if (seq != Seq)
				{
					return false;
				}
				Takes = take;
				Holder = who;
				return true;
			}
		}

		/// <summary>The first byte of every Workshop message (the mod's own channel, so only for telling a stray packet apart).</summary>
		internal const byte Tag = 0xB5;

		/// <summary>The messages' layout and meaning. Raise it with any change to what they carry.</summary>
		internal const byte Version = 40;
		internal const int SecondBarrelBit = 0x8000;
		internal const float CatchupStarted = -1f;

		/// <summary>How often the host sends its state, in seconds.</summary>
		internal const float StateInterval = 0.1f;
		internal const float SprintStateInterval = 0.04f;
		internal const int TruckIceHistory = 8;

		internal enum Msg : byte
		{
			/// <summary>Follower to host: send me everything (its chase is built).</summary>
			Hello = 1,
			/// <summary>Host to all: the boss's state.</summary>
			State = 2,
			/// <summary>Host to all: an attack started.</summary>
			Attack = 3,
			/// <summary>Follower to host: damage this machine's car or gun did to the Yeti.</summary>
			Hit = 4,
			/// <summary>Follower to host: a shot hit a gift stack brace.</summary>
			Prop = 5,
			/// <summary>Either way: the ammo barrel of attack N was taken (the host passes a follower's on).</summary>
			Ammo = 6,
			// Message 7 carried the follower's car figures before truck cruise became a host setting.
			/// <summary>
			/// Holder to all, unreliably: the barrel's physics body as the machine holding it has it (the others play it back, as Open
			/// World's traffic plays back the bodies another machine holds).
			/// </summary>
			Barrel = 8,
			/// <summary>Follower to host: its car is about to touch the barrel, it takes the body (a claim on take number N).</summary>
			Take = 9,
			/// <summary>Host to all, reliably: who holds the barrel of attack N from take number M (the host settles takes, first come).</summary>
			Holder = 10,
			/// <summary>The barrel's holder to all, reliably: a car set barrel N off (a blast or a slick at a point).</summary>
			Burst = 12,
			/// <summary>Any machine to all, reliably: a results row (its own driver's; the host's also the AI's).</summary>
			Result = 13,
			/// <summary>Follower to host: a wheel impact in the indicated combat zone.</summary>
			WheelRam = 14,
			/// <summary>A follower's exposed gun hit, echoed by the host only if the target accepted it.</summary>
			Shot = 15,
			/// <summary>A follower's ammo present claim, echoed by the host when granted.</summary>
			Resupply = 16,
			/// <summary>A driver's own catch-up pickup or the unrolled distance where the driver was released.</summary>
			Catchup = 17,
		}

		internal static byte[] Catchup(float distance)
		{
			using var stream = new MemoryStream();
			using BinaryWriter writer = Start(stream, Msg.Catchup);
			writer.Write(distance);
			return stream.ToArray();
		}

		internal static bool ReadCatchup(byte[] data, out float distance)
		{
			distance = 0f;
			if (Kind(data) != Msg.Catchup || data.Length != 7)
			{
				return false;
			}
			using BinaryReader reader = Body(data);
			distance = reader.ReadSingle();
			return Finite(distance) && (distance == CatchupStarted || distance >= 0f);
		}

		internal static byte[] Resupply(int index)
		{
			using MemoryStream m = new MemoryStream(7);
			using BinaryWriter w = Start(m, Msg.Resupply);
			w.Write(index);
			return m.ToArray();
		}

		internal static bool ReadResupply(byte[] data, out int index)
		{
			index = Kind(data) == Msg.Resupply && data.Length == 7 ? BitConverter.ToInt32(data, 3) : -1;
			return index >= 0;
		}

		internal static byte[] Shot(int id, BossBrain.Zone zone, BossBrain.State phase, float damage)
		{
			using MemoryStream m = new MemoryStream(13);
			using BinaryWriter w = Start(m, Msg.Shot);
			w.Write(id);
			w.Write((byte)zone);
			w.Write((byte)phase);
			w.Write(damage);
			return m.ToArray();
		}

		internal static bool ReadShot(byte[] data, out int id, out BossBrain.Zone zone, out BossBrain.State phase, out float damage)
		{
			id = 0;
			zone = default;
			phase = default;
			damage = 0f;
			if (Kind(data) != Msg.Shot || data.Length != 13)
			{
				return false;
			}
			id = BitConverter.ToInt32(data, 3);
			zone = (BossBrain.Zone)data[7];
			phase = (BossBrain.State)data[8];
			damage = BitConverter.ToSingle(data, 9);
			return damage > 0f && damage <= 200f;
		}

		/// <summary>How a barrel went off when a car touched it.</summary>
		internal enum BurstKind : byte { Blast = 1, Slick = 2, Ammo = 3 }

		/// <summary>How often the host sends its barrel's state, in seconds (Open World's 15 a second for bodies).</summary>
		internal const double BarrelInterval = 1.0 / 15.0;

		internal static byte[] Hello() => new byte[] { Tag, Version, (byte)Msg.Hello };

		/// <summary>The kind of a message, or 0 if it is not a Workshop message of this layout.</summary>
		internal static Msg Kind(byte[] data)
		{
			return data != null && data.Length >= 3 && data[0] == Tag && data[1] == Version ? (Msg)data[2] : 0;
		}

		internal static byte[] Write(BossSnapshot s)
		{
			using MemoryStream m = new MemoryStream(64);
			using BinaryWriter w = Start(m, Msg.State);
			w.Write(s.Clock);
			w.Write(s.Distance);
			w.Write(s.Speed);
			w.Write(s.Acceleration);
			w.Write(s.Health);
			w.Write(s.CombatTime);
			w.Write(s.Door);
			w.Write(s.ConfigScale);
			w.Write((byte)s.Phase);
			w.Write((byte)s.Zone);
			w.Write((byte)Math.Clamp(s.FieldCars, 0, 255));
			w.Write(s.TruckGone);
			w.Write(s.RoofCoverAge);
			w.Write(s.FinaleAge);
			w.Write(s.FinaleDistance);
			w.Write(s.CrashAge);
			int waveCount = Math.Min(s.ResupplyWaves?.Length ?? 0, byte.MaxValue);
			w.Write((byte)waveCount);
			for (int i = 0; i < waveCount; i++)
			{
				ResupplyWave wave = s.ResupplyWaves[i];
				w.Write(wave.Index);
				w.Write(wave.DroppedAt);
				w.Write(wave.Taken);
			}
			w.Write(s.Wreck.X);
			w.Write(s.Wreck.Y);
			w.Write(s.Wreck.Z);
			w.Write(s.Wreck.Yaw);
			w.Write(s.Wreck.VelocityX);
			w.Write(s.Wreck.VelocityZ);
			int icePoints = Math.Min(s.TruckIce?.Length ?? 0, TruckIceHistory);
			w.Write((byte)icePoints);
			for (int i = 0; i < icePoints; i++)
			{
				TruckIcePoint point = s.TruckIce[i];
				w.Write(point.At);
				w.Write(point.X);
				w.Write(point.Z);
				w.Write(point.RightX);
				w.Write(point.RightZ);
				w.Write(point.HalfWidth);
			}
			int count = Math.Min(s.Decisions?.Length ?? 0, 255);
			w.Write((byte)count);
			for (int i = 0; i < count; i += 8)
			{
				byte bits = 0;
				for (int b = 0; b < 8 && i + b < count; b++)
				{
					bits |= (byte)(s.Decisions[i + b] ? 1 << b : 0);
				}
				w.Write(bits);
			}
			w.Write((byte)(s.RamSeq & 0xFF));
			w.Write(s.RamTarget);
			w.Write(s.RamActive);
			w.Write(s.RamLane);
			w.Write(s.RamAge);
			w.Write(s.HitchPitch);
			w.Write(s.HitchYaw);
			w.Write(s.HitchRoll);
			int drivers = s.Tow.Drivers?.Length ?? 0;
			w.Write((byte)drivers);
			if (drivers > 0)
			{
				w.Write((byte)s.Tow.Destination);
				w.Write(s.Tow.TruckStart);
				w.Write(s.Tow.TruckReady);
				w.Write(s.Tow.Release);
				w.Write(s.Tow.Begin);
				w.Write(s.Tow.PackStart);
				w.Write(s.Tow.CruiseTime);
				w.Write(s.Tow.Lifts);
				foreach (ulong driver in s.Tow.Drivers)
				{
					w.Write(driver);
				}
				w.Write(s.Tow.Pickups != null);
				if (s.Tow.Pickups != null)
				{
					foreach (var pickup in s.Tow.Pickups)
					{
						w.Write(pickup.HasValue);
						if (pickup is { } p)
						{
							w.Write(p.X);
							w.Write(p.Y);
							w.Write(p.Z);
							w.Write(p.ForwardX);
							w.Write(p.ForwardZ);
							w.Write(p.Speed);
						}
					}
				}
			}
			w.Write((byte)(s.Gifts?.Length ?? 0));
			if (s.Gifts != null)
			{
				foreach (GiftSpill spill in s.Gifts)
				{
					w.Write(spill.Index);
					w.Write(spill.Start);
					w.Write(spill.Cleared);
				}
			}
			return m.ToArray();
		}

		internal static bool Read(byte[] data, out BossSnapshot s)
		{
			s = default;
			if (Kind(data) != Msg.State)
			{
				return false;
			}
			try
			{
				using BinaryReader r = Body(data);
				s.Clock = r.ReadSingle();
				s.Distance = r.ReadSingle();
				s.Speed = r.ReadSingle();
				s.Acceleration = r.ReadSingle();
				s.Health = r.ReadSingle();
				s.CombatTime = r.ReadSingle();
				s.Door = r.ReadSingle();
				s.ConfigScale = r.ReadSingle();
				byte phase = r.ReadByte(), zone = r.ReadByte();
				s.FieldCars = r.ReadByte();
				s.TruckGone = r.ReadBoolean();
				s.RoofCoverAge = r.ReadSingle();
				s.FinaleAge = r.ReadSingle();
				s.FinaleDistance = r.ReadSingle();
				s.CrashAge = r.ReadSingle();
				int waveCount = r.ReadByte();
				s.ResupplyWaves = waveCount == 0 ? Array.Empty<ResupplyWave>() : new ResupplyWave[waveCount];
				int previousWave = -1;
				for (int i = 0; i < waveCount; i++)
				{
					var wave = new ResupplyWave(r.ReadInt32(), r.ReadSingle(), r.ReadByte());
					if (wave.Index <= previousWave || wave.Index > (int.MaxValue - 2) / TruckFinaleRules.GiftsPerWave ||
						!Finite(wave.DroppedAt) || wave.DroppedAt <= 0f || wave.DroppedAt > s.FinaleAge ||
						wave.Taken >= 1 << TruckFinaleRules.GiftsPerWave)
					{
						return false;
					}
					s.ResupplyWaves[i] = wave;
					previousWave = wave.Index;
				}
				s.Wreck = new TruckWreck(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
				int icePoints = r.ReadByte();
				if (icePoints > TruckIceHistory)
				{
					return false;
				}
				s.TruckIce = icePoints == 0 ? Array.Empty<TruckIcePoint>() : new TruckIcePoint[icePoints];
				float lastIce = -1f;
				for (int i = 0; i < icePoints; i++)
				{
					var point = new TruckIcePoint(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
					if (!Finite(point.At) || point.At <= lastIce || point.At > s.Clock || !Finite(point.X) || !Finite(point.Z) ||
						!Finite(point.HalfWidth) || point.HalfWidth < TruckFinaleRules.IceStartHalfWidth || point.HalfWidth > TruckFinaleRules.IceMaxHalfWidth ||
						!Finite(point.RightX) || !Finite(point.RightZ) || Math.Abs(point.RightX) > 1.01f || Math.Abs(point.RightZ) > 1.01f)
					{
						return false;
					}
					s.TruckIce[i] = point;
					lastIce = point.At;
				}
				int count = r.ReadByte();
				s.Decisions = new bool[count];
				for (int i = 0; i < count; i += 8)
				{
					byte bits = r.ReadByte();
					for (int b = 0; b < 8 && i + b < count; b++)
					{
						s.Decisions[i + b] = (bits & (1 << b)) != 0;
					}
				}
				s.RamSeq = r.ReadByte();
				s.RamTarget = r.ReadUInt64();
				s.RamActive = r.ReadBoolean();
				s.RamLane = r.ReadSingle();
				s.RamAge = r.ReadSingle();
				s.HitchPitch = r.ReadSingle();
				s.HitchYaw = r.ReadSingle();
				s.HitchRoll = r.ReadSingle();
				int drivers = r.ReadByte();
				if (drivers > 0)
				{
					if (drivers > TowRules.TransferSlots)
					{
						return false;
					}
					s.Tow.Destination = (BossBrain.Zone)r.ReadByte();
					s.Tow.TruckStart = r.ReadSingle();
					s.Tow.TruckReady = r.ReadSingle();
					s.Tow.Release = r.ReadSingle();
					s.Tow.Begin = r.ReadSingle();
					s.Tow.PackStart = r.ReadSingle();
					s.Tow.CruiseTime = r.ReadSingle();
					s.Tow.Lifts = r.ReadInt32();
					if (s.Tow.Destination is not (BossBrain.Zone.NorthPole or BossBrain.Zone.Village or BossBrain.Zone.Workshop or BossBrain.Zone.ArcticExit) ||
						!Finite(s.Tow.TruckStart) || !Finite(s.Tow.TruckReady) || !Finite(s.Tow.Release) ||
						!Finite(s.Tow.Begin) || s.Tow.Begin < 0f || !Finite(s.Tow.PackStart) ||
						!Finite(s.Tow.CruiseTime) || s.Tow.CruiseTime < 0f || s.Tow.CruiseTime > 100f ||
						s.Tow.Lifts < 0 || s.Tow.Lifts >= (1 << (3 * TowRules.TransferSlots)) ||
						s.Tow.TruckReady <= s.Tow.TruckStart || s.Tow.Release < 0f)
					{
						return false;
					}
					s.Tow.Drivers = new ulong[drivers];
					for (int i = 0; i < drivers; i++)
					{
						s.Tow.Drivers[i] = r.ReadUInt64();
						if (Array.IndexOf(s.Tow.Drivers, s.Tow.Drivers[i], 0, i) >= 0)
						{
							return false;
						}
					}
					if (r.ReadBoolean())
					{
						s.Tow.Pickups = new TowRules.FlightPickup?[TowRules.TransferSlots];
						for (int slot = 0; slot < s.Tow.Pickups.Length; slot++)
						{
							if (r.ReadBoolean())
							{
								var p = new TowRules.FlightPickup(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(),
									r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
								if (!Finite(p.X) || !Finite(p.Y) || !Finite(p.Z) || !Finite(p.ForwardX) || !Finite(p.ForwardZ) ||
									!Finite(p.Speed) || p.Speed < 0f || p.Speed > 220f)
								{
									return false;
								}
								s.Tow.Pickups[slot] = p;
							}
						}
					}
				}
				int spills = r.ReadByte();
				if (spills > CourseLayout.GiftStacks.Length)
				{
					return false;
				}
				s.Gifts = spills == 0 ? Array.Empty<GiftSpill>() : new GiftSpill[spills];
				int previous = -1;
				for (int i = 0; i < spills; i++)
				{
					byte index = r.ReadByte();
					float start = r.ReadSingle();
					byte cleared = r.ReadByte();
					if (index <= previous || index >= CourseLayout.GiftStacks.Length || !Finite(start) || start < 0f ||
						start > s.Clock)
					{
						return false;
					}
					s.Gifts[i] = new GiftSpill(index, start, cleared);
					previous = index;
				}
				s.Phase = (BossBrain.State)phase;
				s.Zone = (BossBrain.Zone)zone;
				return phase <= (byte)BossBrain.State.TruckCrash && zone <= (byte)BossBrain.Zone.ArcticExit &&
					Finite(s.Clock) && Finite(s.Distance) && Finite(s.Speed) && Finite(s.Acceleration) && Finite(s.Health) && Finite(s.CombatTime) &&
					Finite(s.Door) && Finite(s.ConfigScale) && Finite(s.RamLane) && Finite(s.RamAge) && s.RamAge >= 0f && Finite(s.FinaleDistance) &&
					Finite(s.RoofCoverAge) && (s.RoofCoverAge == -1f || s.RoofCoverAge >= 0f) &&
					Finite(s.FinaleAge) && s.FinaleAge >= 0f && Finite(s.CrashAge) && s.CrashAge >= 0f &&
					Finite(s.Wreck.X) && Finite(s.Wreck.Y) && Finite(s.Wreck.Z) && Finite(s.Wreck.Yaw) &&
					Finite(s.Wreck.VelocityX) && Finite(s.Wreck.VelocityZ) &&
					Finite(s.HitchPitch) && Finite(s.HitchYaw) && Finite(s.HitchRoll);
			}
			catch (EndOfStreamException)
			{
				return false;
			}
		}

		internal static byte[] Write(AttackCue a)
		{
			using MemoryStream m = new MemoryStream(32);
			using BinaryWriter w = Start(m, Msg.Attack);
			w.Write((ushort)a.Seq);
			w.Write((byte)a.Kind);
			w.Write((byte)a.SecondBarrel);
			w.Write(a.Start);
			w.Write(a.TargetDistance);
			w.Write(a.TargetSpeed);
			w.Write(a.TargetLateral);
			w.Write(a.Truck);
			if (a.Kind == BossBrain.Throw.IceWall)
			{
				w.Write(a.WallDistance);
			}
			else if (a.Kind is BossBrain.Throw.BrakeCheck or BossBrain.Throw.Cutoff)
			{
				w.Write(a.TargetPeer);
			}
			return m.ToArray();
		}

		internal static bool Read(byte[] data, out AttackCue a)
		{
			a = default;
			if (Kind(data) != Msg.Attack)
			{
				return false;
			}
			try
			{
				using BinaryReader r = Body(data);
				a.Seq = r.ReadUInt16();
				byte kind = r.ReadByte();
				a.SecondBarrel = (BossBrain.Throw)r.ReadByte();
				a.Start = r.ReadSingle();
				a.TargetDistance = r.ReadSingle();
				a.TargetSpeed = r.ReadSingle();
				a.TargetLateral = r.ReadSingle();
				a.Truck = r.ReadBoolean();
				a.Kind = (BossBrain.Throw)kind;
				if (a.Kind == BossBrain.Throw.IceWall)
				{
					a.WallDistance = r.ReadSingle();
				}
				else if (a.Kind is BossBrain.Throw.BrakeCheck or BossBrain.Throw.Cutoff)
				{
					a.TargetPeer = r.ReadUInt64();
				}
				return kind > (byte)BossBrain.Throw.None && kind <= (byte)BossBrain.Throw.Cutoff &&
					a.Seq < SecondBarrelBit && (!a.Truck || BossBrain.IsTruckAttack(a.Kind)) &&
					(a.SecondBarrel == BossBrain.Throw.None || (BossBrain.IsBarrel(a.Kind) && BossBrain.IsBarrel(a.SecondBarrel))) &&
				Finite(a.Start) && Finite(a.TargetDistance) && Finite(a.TargetSpeed) && Finite(a.TargetLateral) && Finite(a.WallDistance);
			}
			catch (EndOfStreamException)
			{
				return false;
			}
		}

		internal static byte[] Hit(float damage)
		{
			using MemoryStream m = new MemoryStream(8);
			using BinaryWriter w = Start(m, Msg.Hit);
			w.Write(damage);
			return m.ToArray();
		}

		internal static bool ReadHit(byte[] data, out float damage)
		{
			damage = 0f;
			if (Kind(data) != Msg.Hit || data.Length < 7)
			{
				return false;
			}
			damage = BitConverter.ToSingle(data, 3);
			// One claim is one shot or ram: nothing in the fight does more than this.
			return Finite(damage) && damage > 0f && damage <= 200f;
		}

		internal static byte[] WheelRam(BossBrain.Zone zone, float damage, bool truck = false)
		{
			using MemoryStream m = new MemoryStream(9);
			using BinaryWriter w = Start(m, Msg.WheelRam);
			w.Write((byte)zone);
			w.Write(damage);
			w.Write(truck);
			return m.ToArray();
		}

		internal static bool ReadWheelRam(byte[] data, out BossBrain.Zone zone, out float damage, out bool truck)
		{
			zone = default;
			damage = 0f;
			truck = false;
			if (Kind(data) != Msg.WheelRam || data.Length != 9)
			{
				return false;
			}
			zone = (BossBrain.Zone)data[3];
			damage = BitConverter.ToSingle(data, 4);
			truck = data[8] != 0;
			return zone is BossBrain.Zone.ArcticStart or BossBrain.Zone.NorthPole or BossBrain.Zone.Village or BossBrain.Zone.Finale &&
				(!truck || zone == BossBrain.Zone.Finale) &&
				Finite(damage) && damage > 0f && damage <= BossBrain.MaxWheelRamDamage;
		}

		internal static byte[] Result(int race, RunStats.Outcome outcome, RunStats.Row row)
		{
			using MemoryStream m = new MemoryStream(64);
			using BinaryWriter w = Start(m, Msg.Result);
			w.Write(race);
			w.Write((byte)outcome);
			w.Write(row.Key);
			w.Write(row.Human);
			w.Write(row.Damage);
			w.Write((ushort)System.Math.Min(row.Dodges, ushort.MaxValue));
			w.Write((ushort)System.Math.Min(row.Respawns, ushort.MaxValue));
			w.Write(row.Time);
			string name = row.Name ?? "";
			w.Write(name.Length > 24 ? name.Substring(0, 24) : name);
			return m.ToArray();
		}

		internal static bool ReadResult(byte[] data, out int race, out RunStats.Outcome outcome, out RunStats.Row row)
		{
			race = 0;
			outcome = default;
			row = null;
			if (Kind(data) != Msg.Result || data.Length > 136)
			{
				return false;
			}
			try
			{
				using BinaryReader r = Body(data);
				race = r.ReadInt32();
				outcome = (RunStats.Outcome)r.ReadByte();
				row = new RunStats.Row
				{
					Key = r.ReadUInt64(), Human = r.ReadBoolean(), Damage = r.ReadSingle(), Dodges = r.ReadUInt16(), Respawns = r.ReadUInt16(),
					Time = r.ReadSingle(), Name = r.ReadString(),
				};
				if (row.Name.Length > 24)
				{
					row.Name = row.Name.Substring(0, 24);
				}
				return r.BaseStream.Position == r.BaseStream.Length && outcome <= RunStats.Outcome.Escaped &&
					Finite(row.Damage) && row.Damage >= 0f && (float.IsNaN(row.Time) || (Finite(row.Time) && row.Time >= 0f));
			}
			catch (System.Exception e) when (e is EndOfStreamException || e is System.FormatException)
			{
				return false;
			}
		}

		internal static byte[] Burst(int seq, int take, BurstKind kind, float x, float y, float z)
		{
			using MemoryStream m = new MemoryStream(20);
			using BinaryWriter w = Start(m, Msg.Burst);
			w.Write((ushort)(seq & 0xFFFF));
			w.Write((byte)take);
			w.Write((byte)kind);
			w.Write(x);
			w.Write(y);
			w.Write(z);
			return m.ToArray();
		}

		internal static bool ReadBurst(byte[] data, out int seq, out int take, out BurstKind kind, out float x, out float y, out float z)
		{
			seq = take = 0;
			kind = 0;
			x = y = z = 0f;
			if (Kind(data) != Msg.Burst || data.Length != 19)
			{
				return false;
			}
			seq = BitConverter.ToUInt16(data, 3);
			take = data[5];
			kind = (BurstKind)data[6];
			x = BitConverter.ToSingle(data, 7);
			y = BitConverter.ToSingle(data, 11);
			z = BitConverter.ToSingle(data, 15);
			return (kind is BurstKind.Blast or BurstKind.Slick or BurstKind.Ammo) && Finite(x) && Finite(y) && Finite(z);
		}

		internal static byte[] Prop(int index) => new byte[] { Tag, Version, (byte)Msg.Prop, (byte)index };

		internal static bool ReadProp(byte[] data, out int index)
		{
			index = Kind(data) == Msg.Prop && data.Length >= 4 ? data[3] : -1;
			return index >= 0;
		}

		/// <summary>
		/// An ammo barrel taken. From a guest it is a claim (<paramref name="winner"/> 0); from the host it names the machine whose car got
		/// the barrel, so only that machine refills.
		/// </summary>
		internal static byte[] Ammo(int seq, ulong winner)
		{
			byte[] data = new byte[5 + 8];
			data[0] = Tag;
			data[1] = Version;
			data[2] = (byte)Msg.Ammo;
			data[3] = (byte)(seq & 0xFF);
			data[4] = (byte)((seq >> 8) & 0xFF);
			for (int i = 0; i < 8; i++)
			{
				data[5 + i] = (byte)(winner >> (8 * i));
			}
			return data;
		}

		internal static bool ReadAmmo(byte[] data, out int seq, out ulong winner)
		{
			winner = 0UL;
			seq = Kind(data) == Msg.Ammo && data.Length >= 13 ? data[3] | data[4] << 8 : -1;
			if (seq < 0)
			{
				return false;
			}
			for (int i = 0; i < 8; i++)
			{
				winner |= (ulong)data[5 + i] << (8 * i);
			}
			return true;
		}

		/// <summary>A claim on the barrel's take number <paramref name="take"/> (the takes this machine has seen).</summary>
		internal static byte[] Take(int seq, int take) =>
			new byte[] { Tag, Version, (byte)Msg.Take, (byte)(seq & 0xFF), (byte)((seq >> 8) & 0xFF), (byte)(take & 0xFF) };

		internal static bool ReadTake(byte[] data, out int seq, out int take)
		{
			bool ok = Kind(data) == Msg.Take && data.Length >= 6;
			seq = ok ? data[3] | data[4] << 8 : -1;
			take = ok ? data[5] : -1;
			return ok;
		}

		/// <summary>The barrel of attack <paramref name="seq"/> is held by <paramref name="who"/> from take <paramref name="take"/>.</summary>
		internal static byte[] Holder(int seq, int take, ulong who)
		{
			using MemoryStream m = new MemoryStream(16);
			using BinaryWriter w = Start(m, Msg.Holder);
			w.Write((ushort)(seq & 0xFFFF));
			w.Write((byte)(take & 0xFF));
			w.Write(who);
			return m.ToArray();
		}

		internal static bool ReadHolder(byte[] data, out int seq, out int take, out ulong who)
		{
			seq = take = -1;
			who = 0UL;
			if (Kind(data) != Msg.Holder || data.Length < 3 + 2 + 1 + 8)
			{
				return false;
			}
			seq = BitConverter.ToUInt16(data, 3);
			take = data[5];
			who = BitConverter.ToUInt64(data, 6);
			return true;
		}

		/// <summary>The barrel of attack <paramref name="seq"/> as the holder's body has it, stamped with the host's real clock.</summary>
		internal static byte[] Write(int seq, BodyState b)
		{
			using MemoryStream m = new MemoryStream(56);
			using BinaryWriter w = Start(m, Msg.Barrel);
			w.Write((ushort)(seq & 0xFFFF));
			w.Write(b.Stamp);
			w.Write(b.X);
			w.Write(b.Y);
			w.Write(b.Z);
			w.Write(b.Qx);
			w.Write(b.Qy);
			w.Write(b.Qz);
			w.Write(b.Qw);
			w.Write(b.Vx);
			w.Write(b.Vy);
			w.Write(b.Vz);
			return m.ToArray();
		}

		internal static bool Read(byte[] data, out int seq, out BodyState b)
		{
			seq = -1;
			b = default;
			if (Kind(data) != Msg.Barrel)
			{
				return false;
			}
			try
			{
				using BinaryReader r = Body(data);
				seq = r.ReadUInt16();
				b.Stamp = r.ReadDouble();
				b.X = r.ReadSingle();
				b.Y = r.ReadSingle();
				b.Z = r.ReadSingle();
				b.Qx = r.ReadSingle();
				b.Qy = r.ReadSingle();
				b.Qz = r.ReadSingle();
				b.Qw = r.ReadSingle();
				b.Vx = r.ReadSingle();
				b.Vy = r.ReadSingle();
				b.Vz = r.ReadSingle();
				return !double.IsNaN(b.Stamp) && !double.IsInfinity(b.Stamp) && Finite(b.X) && Finite(b.Y) && Finite(b.Z) &&
					Finite(b.Qx) && Finite(b.Qy) && Finite(b.Qz) && Finite(b.Qw) && Finite(b.Vx) && Finite(b.Vy) && Finite(b.Vz);
			}
			catch (EndOfStreamException)
			{
				return false;
			}
		}

		private static BinaryWriter Start(MemoryStream m, Msg kind)
		{
			BinaryWriter w = new BinaryWriter(m);
			w.Write(Tag);
			w.Write(Version);
			w.Write((byte)kind);
			return w;
		}

		private static BinaryReader Body(byte[] data) => new BinaryReader(new MemoryStream(data, 3, data.Length - 3));

		private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

		// ---- the network's thread ----------------------------------------------------------------------------------

		/// <summary>The most messages held unread (a chase not built yet reads none): the oldest go.</summary>
		private const int InboxMost = 512;

		private static readonly List<(ulong From, byte[] Data)> inbox = new List<(ulong, byte[])>();
		private static readonly List<(ulong From, byte[] Data)> results = new List<(ulong, byte[])>();

		/// <summary>Messages come on the network's own thread or the main one: held here until the chase reads them.</summary>
		internal static void Received(ulong from, byte[] data)
		{
			Msg kind = Kind(data);
			if (kind == 0)
			{
				return;
			}
			// The lobby may still receive final rows after Stadium is unloaded. Its race seed rejects stale rows.
			var target = kind == Msg.Result ? results : inbox;
			lock (target)
			{
				if (target.Count >= InboxMost)
				{
					target.RemoveAt(0);
				}
				target.Add((from, data));
			}
		}

		/// <summary>The messages come since the last call, in the order they came (null if none).</summary>
		internal static List<(ulong From, byte[] Data)> Take() => Drain(inbox);
		internal static List<(ulong From, byte[] Data)> TakeResults() => Drain(results);

		private static List<(ulong From, byte[] Data)> Drain(List<(ulong From, byte[] Data)> source)
		{
			lock (source)
			{
				if (source.Count == 0)
				{
					return null;
				}
				var list = new List<(ulong, byte[])>(source);
				source.Clear();
				return list;
			}
		}

		/// <summary>Forgets what was held for the last race (a new scene).</summary>
		internal static void Reset()
		{
			lock (inbox)
			{
				inbox.Clear();
			}
		}
	}
}
