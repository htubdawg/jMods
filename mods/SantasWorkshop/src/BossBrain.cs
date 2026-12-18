using System;
using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>Owns the chase clock, shared health and zone gates independently of the scene.</summary>
	internal sealed class BossBrain
	{
		internal enum State { Chasing, Sprinting, Regrouping, Workshop, Cleared, Escaped, TruckFight, TruckCrash }
		internal enum Zone { ArcticStart, NorthPole, Village, Workshop, Finale, ArcticExit }
		/// <summary>The attacks. <see cref="FrostBolt"/> and <see cref="IceWall"/> are the roof Yeti's ice magic (the finale).</summary>
		internal enum Throw { None, AmmoRoll, Underhand, Explosive, IceBarrel, Snow, Ice, BrakeCheck, FrostBolt, IceWall, Cutoff }

		internal const float MaxHealth = 100f;
		internal const float TruckDurability = 36f;
		internal const float CrashDuration = TruckFinaleRules.WreckSlideTime + 0.4f;
		internal const float MinHealthScale = 0.25f;
		internal const float MaxHealthScale = 4f;
		/// <summary>
		/// The 6:30 escape clock runs during combat, so transfers and the Workshop drive give the pack a breather.
		/// </summary>
		internal const float TimeLimit = 390f;
		internal const float UnderhandRelease = 23f / 24f;
		internal const float UnderhandDuration = 45f / 24f;
		internal const float CutoffRelease = 0.48f;
		internal const float CutoffPeak = 1.22f;
		internal const float CutoffDuration = 2.4f;
		internal const float BrakeRelease = 0.65f;
		private const float BrakeEnd = 1.4f;
		private const float FirstAttack = 3f;
		private const float AttackInterval = 4.8f;
		private const float FinaleAttackInterval = 4.15f;
		internal const int DefaultDashboardSpeed = 158;
		// Half Grip 0.419 SpeedDashboard.SpeedToDisplay.
		internal const float DashboardSpeedScale = 1.8f;
		internal const float LaunchSpeed = 96f;
		private const float LaunchEnd = 103f;
		internal const float TrailerClearance = 60f; // Distance behind the tractor for the trailer and car to clear.
		internal const float FrontIceBraking = 125f;
		internal const float FrontRamWarning = 1.25f;
		private const float FrontFreezeTime = 1.65f;
		private const float FrontRamDuration = 6.75f;
		private const float FrontRamBoost = 22f;
		private const float ChaseAcceleration = 28f;
		private const float ChaseBraking = 180f;
		private const float RoadBraking = 45f;
		private const float CornerAcceleration = 40f;
		private const float SprintCornerAcceleration = 150f;
		private const float RoadProbeStep = 10f;
		internal const float TransferSpeed = 165f;
		internal const float SprintSpeed = 375f;
		private const float SprintPull = 115f, SprintBraking = 180f;
		internal const float TransferBoostDistance = 160f;
		internal const float TransferBoostSpeed = 13f;
		private const float TransferBoostPull = 24f;
		private const float TransferAcceleration = 72f;
		private const float TransferBraking = 96f;
		private const int MaxAttackBarrelsWithoutAmmo = 2;
		private float transferStartedAt;
		/// <summary>
		/// Owner (2026-12-05): tailgating was safe, since attacks only came 72–240 units behind the tractor. A car closer than
		/// <see cref="CloseGap"/> (five car lengths, 70 units, past the trailer's rear about 55 behind) but not alongside (<see cref="CloseMinGap"/>)
		/// for <see cref="CloseHold"/> seconds gets a heavy barrel dropped off the back.
		/// </summary>
		internal const float CloseGap = 125f, CloseMinGap = 58f, CloseHold = 2f;
		/// <summary>A close attack may come this much sooner than the next ordinary one, so sitting close never buys a rest.</summary>
		private const float CloseEarly = 1.5f;
		// Check for an aligned driver before the early heavy-barrel drop claims the same attack window.
		private const float BrakeEarly = CloseEarly + 0.25f;

		// The workshop is a breather. Its health floor matches the preceding combat zone.
		private static readonly float[] HealthFloors = { 80f, 55f, 30f, 30f, 0f };
		private static readonly Throw[] BarrelHazards = { Throw.Explosive, Throw.IceBarrel, Throw.Underhand };
		/// <summary>
		/// Owner (2026-12-05): in the two-Yeti phase the roof Yeti casts and the trailer's Yeti only drops a barrel now and then
		/// (<see cref="Throw.None"/> marks a barrel slot: ammo and a hazard by turns). Brake checks depend on the pack's position.
		/// </summary>
		private static readonly Throw[] TwoYetiAttacks = { Throw.FrostBolt, Throw.None, Throw.IceWall,
			Throw.FrostBolt, Throw.None, Throw.IceWall };
		private static readonly Throw[] TwoYetiHazards = { Throw.Explosive, Throw.IceBarrel, Throw.Underhand };
		/// <summary>How far the trailer's doors open in the two-Yeti phase, to drop a barrel: a crack.</summary>
		internal const float DoorAjar = 0.4f;
		private static readonly Throw[] WinterAttacks = { Throw.Snow, Throw.Ice,
			Throw.Explosive, Throw.IceBarrel, Throw.Underhand };
		private readonly LoopCourse course;
		private readonly Rng rng;
		private readonly Rng cutoffRng;
		private readonly Rng villageBarrelRng;
		/// <summary>The host's CFG scale, read once when the chase starts.</summary>
		internal float ConfigScale { get; private set; }
		/// <summary>Cars in the field, AI included. Grows as the stock grid spawns after the scene callback.</summary>
		internal int FieldCars { get; private set; } = 1;
		/// <summary>Owner (2026-12-04): each car past the first adds 60% health, so six cars face 4.0x.</summary>
		internal float HealthScale => ConfigScale * FieldScale(FieldCars);
		internal const float HealthPerExtraCar = 0.6f;
		internal static float FieldScale(int cars) => 1f + HealthPerExtraCar * Math.Max(0, cars - 1);

		/// <summary>Where the tractor waits at the start, behind the Arctic ice wall it bursts through at green.</summary>
		internal const float StartDistance = -168f;
		/// <summary>The tractor's front bumper ahead of its pivot (5.66 m), shared with the scene's collision box.</summary>
		internal const float TractorBumper = 5.66f * 3.3f;
		internal float Distance { get; private set; } = StartDistance;
		internal float Speed { get; private set; } = LaunchSpeed;
		internal float CruiseSpeed { get; }
		internal float CombatRoadSpeed { get; private set; }
		/// <summary>The current combat target after attack and debris overrides.</summary>
		internal float? CombatTargetSpeed { get; private set; }
		internal const float AttackDamageScale = 1.10f;
		// Store health as a percentage so gate positions are identical at every scale.
		internal float Health { get; private set; } = MaxHealth;
		internal float Elapsed { get; private set; }
		/// <summary>Seconds spent fighting (<see cref="State.Chasing"/>), the only time the escape clock counts.</summary>
		internal float CombatTime { get; private set; }
		internal float TimeLeft => Math.Max(0f, TimeLimit - CombatTime);
		internal State Phase { get; private set; }
		internal bool Fighting => Phase is State.Chasing or State.TruckFight;
		internal bool TruckTarget => Phase == State.TruckFight;
		internal float FinaleDistance { get; private set; }
		internal float FinaleAge => RoofDefeated ? Math.Max(0.001f, Elapsed - finaleAt) : 0f;
		private readonly List<ResupplyWave> resupplyWaves = new List<ResupplyWave>(2);
		private int nextResupplyWave;
		internal IReadOnlyList<ResupplyWave> ResupplyWaves => resupplyWaves;
		private float FinaleLapStart => Math.Max(FinaleDistance,
			ZoneStart(Zone.Finale) + course.Legs[CourseLayout.VillageToLake].Length - CourseLayout.HallLocal - WorkshopStageLayout.Exit);
		internal float GiftMark(int wave) =>
			TruckFinaleRules.WaveDistance(FinaleLapStart, course.Legs[CourseLayout.LakeLoop].Length, wave);

		internal bool TryGiftWave(int gift, out ResupplyWave wave)
		{
			int index = GiftWaveIndex(gift);
			if (index >= 0)
			{
				wave = resupplyWaves[index];
				return true;
			}
			wave = default;
			return false;
		}

		internal void CollectGift(int gift)
		{
			int index = GiftWaveIndex(gift);
			if (index >= 0)
			{
				resupplyWaves[index] = resupplyWaves[index].TakeGift(gift);
			}
		}

		private int GiftWaveIndex(int gift)
		{
			if (gift < 0) return -1;
			int wave = gift / TruckFinaleRules.GiftsPerWave;
			for (int i = 0; i < resupplyWaves.Count; i++)
			{
				if (resupplyWaves[i].Index == wave) return i;
			}
			return -1;
		}

		internal float CrashAge => float.IsNegativeInfinity(crashAt) ? 0f : Math.Max(0.001f, Elapsed - crashAt);
		private float finaleAt = float.NegativeInfinity, crashAt = float.NegativeInfinity, crashSpeed;
		internal Zone CurrentZone { get; private set; }
		internal Throw Attack { get; private set; }
		internal Throw SecondBarrel { get; private set; }
		internal float AttackTime { get; private set; }
		internal float Door { get; private set; }
		internal bool TruckGone { get; private set; }
		internal bool Launching => Phase == State.Chasing && Distance < LaunchEnd;
		internal bool FrontRamActive => Fighting && frontRamAt >= 0f;
		internal float FrontRamAge => FrontRamActive ? Math.Max(0f, Elapsed - frontRamAt) : 0f;
		internal bool CanDamage => BayExposed || (RoofExposed && !FormingRoofCover) || TruckTarget;
		internal const float MaxWheelRamDamage = 66f;
		internal bool CanRamWheels => Fighting && !Launching && !FormingRoofCover;
		/// <summary>The Yeti in the trailer can be hit through the open door (never in the two-Yeti phase: he hides).</summary>
		internal bool BayExposed => Phase == State.Chasing && !TwoYeti && Door >= 1f && !FrontRamActive && !IsTruckAttack(Attack);
		/// <summary>The roof Yeti remains the target. His ice cover is tested against each shot.</summary>
		internal bool RoofExposed => Phase == State.Chasing && TwoYeti;
		// The finale starts at the Workshop gate, so half the roof Yeti's own share is 15% of the full chase bar.
		private static readonly float RoofCoverHealth = (HealthFloors[(int)Zone.Workshop] + HealthFloors[(int)Zone.Finale]) * 0.5f;
		private float roofCoverAt = float.NegativeInfinity;
		internal float RoofCoverAge => float.IsNegativeInfinity(roofCoverAt) ? -1f : Math.Max(0f, Elapsed - roofCoverAt);
		internal bool FormingRoofCover => RoofExposed && RoofCoverAge >= 0f && RoofCoverAge < UnderhandDuration;
		internal bool RoofCover => RoofExposed && RoofCoverAge >= UnderhandRelease;
		/// <summary>
		/// Owner (2026-12-05): the Yeti picked up at the Workshop rides the trailer roof in the finale and is the one to hit; the
		/// trailer's Yeti hides.
		/// </summary>
		internal bool TwoYeti => CurrentZone == Zone.Finale;
		internal static bool IsTruckAttack(Throw kind) => kind is Throw.BrakeCheck or Throw.Cutoff;
		internal static float ReleaseTime(Throw kind) => kind switch
		{
			Throw.Cutoff => CutoffRelease,
			Throw.BrakeCheck => BrakeRelease,
			_ => UnderhandRelease,
		};
		internal static float AttackDuration(Throw kind) => kind == Throw.Cutoff ? CutoffDuration : UnderhandDuration;
		internal static bool Braking(float time) => time >= BrakeRelease && time < BrakeEnd;
		internal static bool IsRoofAttack(Throw kind) => kind is Throw.FrostBolt or Throw.IceWall;
		internal static bool IsBarrel(Throw kind) => kind is Throw.AmmoRoll or Throw.Underhand or Throw.Explosive or Throw.IceBarrel;
		private float nextAttack = FirstAttack;
		private float nextBrake;
		private float spillClearsAt;
		private float doorReadyAt = 1f;
		private float debrisSlowUntil;
		private float frontRamAt = -1f;
		private float sprintGoal;
		private bool sprintGoalSet;
		private int rollsWithoutAmmo;
		private int specialIndex;
		private float tailgateTime;
		private int twoYetiIndex, twoYetiBarrels;

		/// <summary>The current attack answers a tailgater (aimed at the car close behind, not spread by threat).</summary>
		internal bool CloseAttack { get; private set; }
		/// <summary>Where the tailgater was when the close attack started.</summary>
		internal float CloseTarget { get; private set; }

		internal BossBrain(LoopCourse course, ulong seed, float healthScale = 1f, int dashboardSpeed = DefaultDashboardSpeed)
		{
			this.course = course;
			rng = new Rng(seed);
			cutoffRng = new Rng(seed ^ 0xC434EAA8727DD6CBUL);
			villageBarrelRng = new Rng(seed ^ 0x39A7C58C2CB66D45UL);
			CruiseSpeed = (dashboardSpeed > 0 ? dashboardSpeed : DefaultDashboardSpeed) / DashboardSpeedScale;
			ConfigScale = float.IsNaN(healthScale) || float.IsInfinity(healthScale)
				? 1f : Math.Clamp(healthScale, MinHealthScale, MaxHealthScale);
		}

		internal LoopCourse Course => course;
		internal bool RoofDefeated => !float.IsNegativeInfinity(finaleAt);

		/// <summary>The distance where a zone begins, or infinity until the road to it is committed.</summary>
		internal float ZoneStart(Zone zone) => course.ZoneStart(zone);

		/// <summary>
		/// After a gate, every fork up to the next loop is an exit, so the truck and the pack leave the loop they are on. The truck
		/// never waits, so it can reach the next loop before any car: it laps that one until the first car arrives.
		/// </summary>
		private bool WantsExit => Phase is State.Cleared or State.Escaped
			|| Phase is State.Sprinting or State.Regrouping && !(Distance >= ZoneStart(CurrentZone + 1));

		internal static bool IsHealthGate(int health) => health > 0 && Array.IndexOf(HealthFloors, (float)health) >= 0;

		/// <summary>Health is kept as a percentage, so raising the field size only changes later damage.</summary>
		internal void SetFieldCars(int cars)
		{
			FieldCars = Math.Max(FieldCars, cars);
		}

		/// <summary>Owner (2026-12-04): combat resumes when the first car arrives. Wrecked cars are absent.</summary>
		internal static float PackLeader(IReadOnlyList<float> sortedActiveDistances)
		{
			return sortedActiveDistances.Count > 0 ? sortedActiveDistances[sortedActiveDistances.Count - 1] : float.NegativeInfinity;
		}

		/// <summary>The lead at which the truck can try to catch a passing driver.</summary>
		internal static bool FrontPassWindow(float lead) => lead >= 34f && lead <= 70f;
		internal static bool FrontPassCleared(float lead) => lead <= -TrailerClearance;
		internal static float FrontFreeze(float age) => Math.Clamp((age - FrontRamWarning) / FrontFreezeTime, 0f, 1f);
		internal static bool FrontPassAborted(float lead, float age) => age <= FrontRamWarning && (lead < 26f || lead > 90f);

		internal bool BeginFrontPass()
		{
			if (!Fighting || Launching || FrontRamActive || IsTruckAttack(Attack))
			{
				return false;
			}
			frontRamAt = Elapsed;
			return true;
		}

		internal void EndFrontRam() => frontRamAt = -1f;

		internal bool CanCutoff => Fighting && !FormingRoofCover && !Launching && !FrontRamActive && Attack == Throw.None &&
			Speed >= 42f && Elapsed >= nextBrake && Elapsed >= spillClearsAt;
		internal bool RollCutoff() => (cutoffRng.Next() & 1UL) == 0;

		/// <summary>Pick a car that will still be alongside the trailer when it moves into the adjacent lane.</summary>
		internal float CutoffScore(float lead, float lateral, float closing, float acrossSpeed, out float sweep)
		{
			float projectedLead = lead + closing * CutoffPeak;
			float side = lateral < 0f ? -1f : 1f;
			float projectedOffset = (lateral + acrossSpeed * CutoffPeak) * side;
			sweep = side * Math.Clamp(projectedOffset - 2f, 5f, 12f);
			if (lead < -68f || lead > -8f || Math.Abs(lateral) < 5.5f ||
				projectedLead < -51f || projectedLead > -13f || projectedOffset < 5.5f || projectedOffset > 21f)
			{
				return float.PositiveInfinity;
			}
			return Math.Abs(projectedLead + 26f) * 0.35f + Math.Abs(projectedOffset - 12f);
		}

		internal bool TryCutoff(float score)
		{
			if (!CanCutoff || !float.IsFinite(score))
			{
				return false;
			}
			BeginTruckAttack(Throw.Cutoff);
			return true;
		}

		/// <summary>The cab changes lanes first and the trailer swings wider as the rig overtakes alongside.</summary>
		internal static (float Cab, float Trailer) CutoffSteering(float time, float sweep)
		{
			float cab = Rise(CutoffRelease, CutoffPeak - 0.18f) - Rise(CutoffPeak, CutoffDuration - 0.16f);
			float trailer = Rise(CutoffRelease + 0.12f, CutoffPeak) - Rise(CutoffPeak, CutoffDuration);
			return (0.56f * sweep * cab, 0.44f * sweep * trailer);

			float Rise(float start, float end)
			{
				float t = Math.Clamp((time - start) / (end - start), 0f, 1f);
				return t * t * (3f - 2f * t);
			}
		}

		internal bool CanBrakeCheck => Fighting && !FormingRoofCover && (CurrentZone == Zone.Village || TwoYeti || TruckTarget) &&
			!FrontRamActive && Attack == Throw.None && Speed >= 42f && Elapsed >= nextBrake &&
			Elapsed >= nextAttack - BrakeEarly && Elapsed >= spillClearsAt;

		/// <summary>Prefer the driver projected to be just behind the trailer when braking starts.</summary>
		internal static float BrakeCheckScore(float rearGap, float offset, float closing)
		{
			float atRelease = rearGap - closing * BrakeRelease;
			return rearGap >= 4f && rearGap <= 42f && Math.Abs(offset) <= 6.5f && closing >= -8f &&
				atRelease >= 4f && atRelease <= 28f ? atRelease : float.PositiveInfinity;
		}

		internal bool TryBrakeCheck(float score)
		{
			if (!CanBrakeCheck || !float.IsFinite(score))
			{
				return false;
			}
			BeginTruckAttack(Throw.BrakeCheck);
			return true;
		}

		private void BeginTruckAttack(Throw attack)
		{
			Attack = attack;
			AttackTime = 0f;
			CloseAttack = false;
			tailgateTime = 0f;
			nextBrake = Elapsed + (TruckTarget ? 4f : 8f);
			nextAttack = Elapsed + (TruckTarget ? 4f : TwoYeti ? FinaleAttackInterval : AttackInterval);
		}

		/// <summary>Return the attack released during this tick exactly once.</summary>
		internal Throw Tick(float dt, float leaderDistance, float playerDistance, float playerSpeed, bool transferReady = true)
		{
			float previousSpeed = Speed;
			CombatTargetSpeed = null;
			Throw released = Advance(dt, leaderDistance, playerDistance, playerSpeed, transferReady);
			acceleration = dt > 0f ? (Speed - previousSpeed) / dt : 0f;
			return released;
		}

		private Throw Advance(float dt, float leaderDistance, float playerDistance, float playerSpeed, bool transferReady)
		{
			Elapsed += dt;
			// The truck decides each fork; after it has gone, the lead car does, so the pack can still drive out to the finish.
			course.Commit(TruckGone ? Math.Max(Distance, leaderDistance) : Distance, WantsExit);
			if (Phase == State.TruckCrash)
			{
				Speed = crashSpeed * Math.Max(0f, 1f - CrashAge / TruckFinaleRules.WreckSlideTime);
				Distance = transferStartedAt + crashSpeed * TruckFinaleRules.WreckTravel(CrashAge);
				if (CrashAge >= CrashDuration)
				{
					Phase = State.Cleared;
					CurrentZone = Zone.ArcticExit;
					TruckGone = true;
					if (float.IsPositiveInfinity(ZoneStart(Zone.ArcticExit)))
					{
						course.Decide(true);
					}
				}
				return Throw.None;
			}
			if (Phase == State.Cleared)
			{
				return Throw.None;
			}
			if (Phase == State.Escaped)
			{
				if (TruckGone)
				{
					return Throw.None;
				}
				if (!sprintGoalSet)
				{
					sprintGoalSet = true;
					sprintGoal = Math.Min(Distance + 410f, course.End - 60f);
				}
				if (DriveTransfer(dt))
				{
					TruckGone = true;
				}
				return Throw.None;
			}

			if (Fighting)
			{
				CombatTime += dt;
			}
			if (CombatTime >= TimeLimit)
			{
				Escape();
				return Throw.None;
			}

			if (TruckTarget)
			{
				return TickTruckFight(dt, playerDistance);
			}
			if (Phase != State.Chasing)
			{
				AdvanceZone(dt, leaderDistance, transferReady);
				return Throw.None;
			}
			if (Launching)
			{
				Speed = MoveToward(Speed, Math.Min(LaunchSpeed, CruiseSpeed), ChaseBraking * dt);
				Distance += Speed * dt;
				return Throw.None;
			}

			// Preview the road so the truck brakes on approach and pulls out of the turn.
			float gap = Distance - playerDistance;
			float roadSpeed = FrontRamRoadSpeed(-gap);
			float targetSpeed = roadSpeed;
			if (!(FrontRamActive && gap < 0f) && Attack == Throw.BrakeCheck && Braking(AttackTime + dt))
			{
				targetSpeed = Math.Min(targetSpeed, 14f);
			}
			if (Elapsed < debrisSlowUntil)
			{
				targetSpeed = Math.Min(targetSpeed, 35f);
			}
			DriveCombat(dt, roadSpeed, targetSpeed);
			float goalDoor = FrontRamActive || IsTruckAttack(Attack) ? 0f
				: TwoYeti ? (IsBarrel(Attack) && AttackTime + dt < UnderhandRelease ? DoorAjar : 0f)
				: Math.Clamp(Elapsed - doorReadyAt, 0f, 1f);
			Door = MoveToward(Door, goalDoor, 3f * dt);

			bool tailgating = !FrontRamActive && gap >= CloseMinGap && gap < CloseGap;
			tailgateTime = tailgating ? tailgateTime + dt : 0f;

			if (Attack != Throw.None)
			{
				float previous = AttackTime;
				AttackTime += dt;
				float releaseAt = ReleaseTime(Attack);
				Throw released = previous < releaseAt && AttackTime >= releaseAt ? Attack : Throw.None;
				if (AttackTime >= AttackDuration(Attack))
				{
					Attack = Throw.None;
					SecondBarrel = Throw.None;
					CloseAttack = false;
				}
				return released;
			}

			if (!TwoYeti && tailgateTime >= CloseHold && Elapsed >= nextAttack - CloseEarly)
			{
				Attack = Throw.Underhand;
				if (CurrentZone == Zone.NorthPole)
				{
					// Early drops take ordinary attack slots. Honor the same ammo limit even when a driver stays close.
					if (rollsWithoutAmmo >= MaxAttackBarrelsWithoutAmmo)
					{
						Attack = Throw.AmmoRoll;
					}
					rollsWithoutAmmo = Attack == Throw.AmmoRoll ? 0 : rollsWithoutAmmo + 1;
				}
				CloseAttack = true;
				CloseTarget = playerDistance;
				tailgateTime = 0f;
				AttackTime = 0f;
				nextAttack = Elapsed + AttackInterval;
				PairVillageBarrel();
				return Throw.None;
			}

			if (!FormingRoofCover && !FrontRamActive && Elapsed >= nextAttack && gap >= (TwoYeti ? CloseMinGap : 72f) && gap <= 240f)
			{
				if (TwoYeti)
				{
					Throw next = TwoYetiAttacks[twoYetiIndex++ % TwoYetiAttacks.Length];
					if (next == Throw.None)
					{
						int drop = twoYetiBarrels++;
						next = (drop & 1) == 0 ? Throw.AmmoRoll : TwoYetiHazards[(drop / 2) % TwoYetiHazards.Length];
					}
					Attack = next;
				}
				else
				{
					bool ammoRoll = (rng.Next() & 1UL) == 0UL || rollsWithoutAmmo >= MaxAttackBarrelsWithoutAmmo;
					Attack = ammoRoll ? Throw.AmmoRoll : NextSpecial();
					rollsWithoutAmmo = ammoRoll ? 0 : rollsWithoutAmmo + 1;
				}
				// Tailgating still affects aim, while both Yetis keep their turns in the attack schedule.
				CloseAttack = TwoYeti && tailgateTime >= CloseHold;
				CloseTarget = playerDistance;
				AttackTime = 0f;
				nextAttack = Elapsed + (TwoYeti ? FinaleAttackInterval : AttackInterval);
				PairVillageBarrel();
			}
			return Throw.None;
		}

		private float FrontRamRoadSpeed(float lead)
		{
			if (FrontRamActive && (FrontPassCleared(lead) || FrontPassAborted(lead, FrontRamAge) || FrontRamAge >= FrontRamDuration))
			{
				EndFrontRam();
			}
			float boost = FrontRamActive && lead > 0f ? FrontRamBoost * FrontFreeze(FrontRamAge) : 0f;
			return RoadSpeed(Distance, CruiseSpeed + boost, RoadBraking);
		}

		private Throw TickTruckFight(float dt, float playerDistance)
		{
			float roadSpeed = FrontRamRoadSpeed(playerDistance - Distance);
			float speed = roadSpeed;
			if (Attack == Throw.BrakeCheck && Braking(AttackTime + dt))
			{
				speed = Math.Min(speed, 14f);
			}
			if (Elapsed < debrisSlowUntil)
			{
				speed = Math.Min(speed, 35f);
			}
			DriveCombat(dt, roadSpeed, speed);
			float age = FinaleAge;
			while (resupplyWaves.Count > 0 && age - resupplyWaves[0].DroppedAt > TruckFinaleRules.GiftFallTime + TruckFinaleRules.GiftLife)
			{
				resupplyWaves.RemoveAt(0);
			}
			while (Distance >= GiftMark(nextResupplyWave))
			{
				resupplyWaves.Add(new ResupplyWave(nextResupplyWave++, age));
			}
			if (Attack != Throw.None)
			{
				float previous = AttackTime;
				AttackTime += dt;
				float releaseAt = ReleaseTime(Attack);
				if (AttackTime >= AttackDuration(Attack))
				{
					Attack = Throw.None;
				}
				return previous < releaseAt && AttackTime >= releaseAt ? Attack : Throw.None;
			}
			return Throw.None;
		}

		// ---- a room: the host sends, the other machines follow (BossRoom) -------------------------------------------

		/// <summary>The host's state as it sends it, its race clock attached.</summary>
		internal BossSnapshot Capture(float clock)
		{
			var decisions = course.Decisions;
			bool[] forks = new bool[decisions.Count];
			for (int i = 0; i < forks.Length; i++)
			{
				forks[i] = decisions[i];
			}
			return new BossSnapshot
			{
				Clock = clock, Distance = Distance, Speed = Speed, Acceleration = acceleration, Health = Health, CombatTime = CombatTime, Door = Door,
				ConfigScale = ConfigScale, Phase = Phase, Zone = CurrentZone, FieldCars = FieldCars, TruckGone = TruckGone,
				RoofCoverAge = RoofCoverAge, FinaleAge = FinaleAge, FinaleDistance = FinaleDistance, ResupplyWaves = resupplyWaves.ToArray(), CrashAge = CrashAge,
				Decisions = forks,
			};
		}

		/// <summary>
		/// A follower takes the host's state, <paramref name="age"/> seconds old by the shared race clock. The road's forks are
		/// replayed first, so the truck's distance means the same road here. Small differences in the truck's place are eased out
		/// over a few ticks; a big one (the first state, a stall) is taken at once.
		/// </summary>
		internal void Follow(BossSnapshot s, float age)
		{
			if (s.Decisions != null)
			{
				for (int i = course.Decisions.Count; i < s.Decisions.Length; i++)
				{
					course.Decide(s.Decisions[i]);
				}
			}
			age = Math.Clamp(age, 0f, 0.5f);
			followAccel = s.TruckGone ? 0f : Math.Clamp(s.Acceleration, -MaxFollowAccel, MaxFollowAccel);
			float speedNow = FollowSpeed(s.Speed + followAccel * age, s.Phase);
			float target = s.Distance + (s.TruckGone ? 0f : (s.Speed + speedNow) * 0.5f * age);
			float error = target - Distance;
			if (Math.Abs(error) > 40f || !following)
			{
				Distance = target;
				correction = 0f;
			}
			else
			{
				// Spread over the next steps (FollowTick), so the truck never jumps between states.
				correction = error;
			}
			following = true;
			Speed = speedNow;
			accelAge = age;
			Health = s.Health;
			CombatTime = s.CombatTime + (s.Phase is State.Chasing or State.TruckFight ? age : 0f);
			Door = s.Door;
			if (s.Phase is not (State.Chasing or State.TruckFight) || Phase != s.Phase)
			{
				Attack = Throw.None;
				EndFrontRam();
			}
			Phase = s.Phase;
			CurrentZone = s.Zone;
			FieldCars = Math.Max(FieldCars, s.FieldCars);
			ConfigScale = Math.Clamp(s.ConfigScale, MinHealthScale, MaxHealthScale);
			TruckGone = s.TruckGone;
			roofCoverAt = s.RoofCoverAge >= 0f ? Elapsed - s.RoofCoverAge - age : float.NegativeInfinity;
			if (FormingRoofCover && IsRoofAttack(Attack))
			{
				Attack = Throw.None;
			}
			FinaleDistance = s.FinaleDistance;
			// A reliable pickup receipt can arrive before the next snapshot carries its claimed bit.
			var waves = s.ResupplyWaves ?? Array.Empty<ResupplyWave>();
			for (int i = 0; i < waves.Length; i++)
			{
				ResupplyWave wave = waves[i];
				if (TryGiftWave(wave.Index * TruckFinaleRules.GiftsPerWave, out ResupplyWave prior))
				{
					waves[i] = new ResupplyWave(wave.Index, wave.DroppedAt, (byte)(wave.Taken | prior.Taken));
				}
			}
			resupplyWaves.Clear();
			resupplyWaves.AddRange(waves);
			finaleAt = s.FinaleAge > 0f ? Elapsed - s.FinaleAge - age : float.NegativeInfinity;
			crashAt = s.CrashAge > 0f ? Elapsed - s.CrashAge - age : float.NegativeInfinity;
		}

		private bool following;
		private float correction;

		private float acceleration, followAccel;

		/// <summary>No truck brakes or pulls harder than this (units/s²): a bigger reading is a hiccup in the states.</summary>
		private const float MaxFollowAccel = SprintBraking;

		/// <summary>How long a follower carries the last acceleration on without a new state (s): then it holds its speed.</summary>
		private const float FollowAccelHold = 0.3f;
		private float accelAge;

		private static float FollowSpeed(float speed, State phase) => phase == State.Sprinting
			? Math.Clamp(speed, 0f, SprintSpeed + TransferBoostSpeed) : Math.Max(0f, speed);

		/// <summary>A follower starts the host's attack, <paramref name="since"/> seconds into it by the shared clock.</summary>
		internal bool BeginAttack(Throw kind, float since)
		{
			if (!Fighting || since >= AttackDuration(kind) || FormingRoofCover && IsRoofAttack(kind))
			{
				return false;
			}
			Attack = kind;
			AttackTime = Math.Max(0f, since);
			return true;
		}

		/// <summary>
		/// A follower's step between the host's states: the truck carries on at the host's speed and the attack plays on the
		/// shared clock. Returns the attack released during this step exactly once, as <see cref="Tick"/> does on the host.
		/// </summary>
		internal Throw FollowTick(float dt)
		{
			Elapsed += dt;
			if (TruckGone)
			{
				return Throw.None;
			}
			// A delayed state after nitro or braking can carry a larger position error. Spread it across multiple steps.
			float ease = Math.Clamp(correction * Math.Min(1f, 6f * dt), -24f * dt, 24f * dt);
			correction -= ease;
			float before = Speed;
			if (accelAge < FollowAccelHold)
			{
				Speed = FollowSpeed(Speed + followAccel * dt, Phase);
			}
			accelAge += dt;
			Distance += (before + Speed) * 0.5f * dt + ease;
			if (!Fighting)
			{
				return Throw.None;
			}
			CombatTime += dt;
			if (Attack == Throw.None)
			{
				return Throw.None;
			}
			float previous = AttackTime;
			AttackTime += dt;
			float releaseAt = ReleaseTime(Attack);
			Throw released = previous < releaseAt && AttackTime >= releaseAt ? Attack : Throw.None;
			if (AttackTime >= AttackDuration(Attack))
			{
				Attack = Throw.None;
			}
			return released;
		}

		/// <summary>The primary attack keeps its usual selection. The Village's second barrel uses a separate draw.</summary>
		private void PairVillageBarrel()
		{
			SecondBarrel = Throw.None;
			if (CurrentZone == Zone.Village && IsBarrel(Attack))
			{
				ulong roll = villageBarrelRng.Next();
				SecondBarrel = (roll & 1UL) == 0 ? Throw.AmmoRoll : BarrelHazards[(int)((roll >> 1) % (ulong)BarrelHazards.Length)];
			}
			if (Attack == Throw.IceBarrel || SecondBarrel == Throw.IceBarrel)
			{
				// Give either barrel's spill time to melt before the next attack.
				spillClearsAt = Elapsed + IceSpill.RollTime + IceSpill.Life;
				nextAttack = spillClearsAt + (TwoYeti ? 0.1f : CloseEarly + 0.1f);
			}
		}

		private Throw NextSpecial()
		{
			if (CurrentZone == Zone.ArcticStart)
			{
				return Throw.Underhand;
			}

			Throw[] attacks = CurrentZone == Zone.NorthPole ? BarrelHazards : WinterAttacks;
			return attacks[specialIndex++ % attacks.Length];
		}

		private void AdvanceZone(float dt, float leaderDistance, bool transferReady)
		{
			Zone nextZone = CurrentZone + 1;
			float boost = TransferBoost(transferStartedAt);
			if (HeadingForWorkshop && Distance < BoardPoint)
			{
				DriveSprint(dt, BoardStart, WorkshopStageLayout.BoardSpeed, boost);
			}
			else if (Phase == State.Sprinting && nextZone != Zone.Workshop)
			{
				float ready = ZoneStart(nextZone) + TowRules.TruckReadyGap;
				DriveSprint(dt, ready, CruiseSpeed, boost);
			}
			else
			{
				DriveOn(dt, CruiseSpeed, boost);
			}
			float start = ZoneStart(nextZone);
			// Let the first driver out of the hall trigger the finale once the roof Yeti is aboard.
			float truckStart = nextZone == Zone.Finale ? BoardPoint : start;
			if (!transferReady || float.IsInfinity(start) || Distance < truckStart || leaderDistance < start)
			{
				return;
			}

			CurrentZone = nextZone;
			specialIndex = 0;
			if (CurrentZone == Zone.Workshop)
			{
				Phase = State.Workshop;
				return;
			}

			Phase = State.Chasing;
			doorReadyAt = Elapsed;
			nextAttack = Elapsed + (TwoYeti ? 0f : FirstAttack);
			if (TwoYeti)
			{
				nextBrake = Math.Max(nextBrake, Elapsed + UnderhandDuration);
			}
		}

		internal bool Hit(float damage, bool wheelRam = false) => ApplyDamage(damage, wheelRam) > 0f;

		/// <summary>Returns only the durability consumed before any gate, immunity or target change.</summary>
		internal float ApplyDamage(float damage, bool wheelRam = false)
		{
			if (!(wheelRam ? CanRamWheels : CanDamage) || !(damage > 0f) || float.IsInfinity(damage) ||
				(wheelRam && damage > MaxWheelRamDamage))
			{
				return 0f;
			}

			float floor = TruckTarget ? 0f : HealthFloors[(int)CurrentZone];
			float scale = TruckTarget ? HealthScale * TruckDurability / MaxHealth : HealthScale;
			float before = Health;
			float remaining = Math.Max(floor, Health - damage / scale);
			if (RoofExposed && RoofCoverAge < 0f && remaining <= RoofCoverHealth)
			{
				// Every run plays the cast, even if a single hit would have emptied the roof Yeti's health.
				Health = RoofCoverHealth;
				roofCoverAt = Elapsed;
				if (IsRoofAttack(Attack))
				{
					Attack = Throw.None;
				}
				return Math.Min(damage, (before - RoofCoverHealth) * scale);
			}
			Health = remaining;
			if (Health == floor)
			{
				transferStartedAt = Distance;
				Attack = Throw.None;
				SecondBarrel = Throw.None;
				EndFrontRam();
				debrisSlowUntil = 0f;
				if (TruckTarget)
				{
					Phase = State.TruckCrash;
					resupplyWaves.Clear();
					crashAt = Elapsed;
					crashSpeed = Speed;
				}
				else if (CurrentZone == Zone.Finale)
				{
					Phase = State.TruckFight;
					FinaleDistance = Distance;
					finaleAt = Elapsed;
					Door = 0f;
					Health = MaxHealth;
					spillClearsAt = 0f;
					nextAttack = Elapsed + 3f;
					nextBrake = Math.Max(nextBrake, Elapsed + 2f);
				}
				else
				{
					Phase = State.Sprinting;
				}
			}
			return Math.Min(damage, (before - remaining) * scale);
		}

		internal bool StunFromDebris()
		{
			if (!Fighting)
			{
				return false;
			}
			debrisSlowUntil = Elapsed + 1.1f;
			return true;
		}

		internal void Escape()
		{
			if (Phase != State.Cleared && Phase != State.Escaped)
			{
				Phase = State.Escaped;
				resupplyWaves.Clear();
				Attack = Throw.None;
				SecondBarrel = Throw.None;
				EndFrontRam();
			}
		}

		// ---- the Workshop: a lead on the pack, then a crawl while the Yeti boards (WorkshopStageLayout) -------------------

		/// <summary>The hall's anchor on the drive, or infinity until the Toy Works road is committed.</summary>
		internal float HallAnchor => ZoneStart(Zone.Workshop) + (CourseLayout.HallLocal - CourseLayout.WorkshopZoneStart);
		/// <summary>The tractor's distance as the Yeti lands on the trailer roof.</summary>
		internal float BoardPoint => HallAnchor + WorkshopStageLayout.BoardAhead;
		/// <summary>The tractor's distance as the Yeti starts the grab: one scene's length of crawl before the board point.</summary>
		internal float BoardStart => BoardPoint - WorkshopStageLayout.BoardSpeed * WorkshopStageLayout.SceneDuration;

		/// <summary>Out of the Village fight on the way to the hall, or through the Workshop itself.</summary>
		private bool HeadingForWorkshop =>
			CurrentZone == Zone.Village && Phase is State.Sprinting or State.Regrouping || Phase == State.Workshop;

		/// <summary>
		/// Seconds into the Workshop scene, from the truck's distance alone (so every machine plays it alike and the Yeti always
		/// meets the bay): negative before it, at or past <see cref="WorkshopStageLayout.SceneDuration"/> once he is aboard. NaN when
		/// there is no scene (the road to the hall isn't committed, or the Yeti escaped).
		/// </summary>
		internal float WorkshopScene => Phase == State.Escaped || float.IsInfinity(HallAnchor)
			? float.NaN : (Distance - BoardStart) / WorkshopStageLayout.BoardSpeed;

		/// <summary>
		/// Owner (2026-12-05): build a bigger gap before the Workshop. From the Village gate the truck sprints, then brakes to arrive
		/// at the crawl just as the scene starts and crawls until the Yeti lands. It still never stops.
		/// </summary>
		internal float TransferBoost(float start)
		{
			if (Phase != State.Sprinting)
			{
				return 0f;
			}
			return Math.Clamp(1f - (Distance - start) / TransferBoostDistance, 0f, 1f);
		}

		/// <summary>Forecast the trailer's arrival using the same acceleration and braking as the live sprint.</summary>
		internal float TowArrivalTime(float ready, float step)
		{
			bool workshop = HeadingForWorkshop;
			float brakeAt = workshop ? BoardStart : ZoneStart(CurrentZone + 1) + TowRules.TruckReadyGap;
			float exitSpeed = workshop ? WorkshopStageLayout.BoardSpeed : CruiseSpeed;
			float distance = Distance, speed = Speed, time = 0f;
			while (distance < ready && time < 90f)
			{
				float boost = Math.Clamp(1f - (distance - transferStartedAt) / TransferBoostDistance, 0f, 1f);
				speed = SprintVelocity(distance, speed, step, brakeAt, exitSpeed, boost);
				distance += speed * step;
				time += step;
			}
			return time;
		}

		private void DriveSprint(float dt, float brakeAt, float exitSpeed, float boost)
		{
			Door = Math.Max(0f, Door - 3f * dt);
			Speed = SprintVelocity(Distance, Speed, dt, brakeAt, exitSpeed, boost);
			Distance += Speed * dt;
		}

		private float SprintVelocity(float distance, float speed, float dt, float brakeAt, float exitSpeed, float boost)
		{
			float before = Math.Max(0f, brakeAt - distance - speed * dt);
			float straightSpeed = Math.Min(SprintSpeed + TransferBoostSpeed * boost,
				(float)Math.Sqrt(exitSpeed * exitSpeed + 2f * SprintBraking * before));
			float targetSpeed = RoadSpeed(distance, straightSpeed, SprintBraking, SprintCornerAcceleration);
			return MoveToward(speed, targetSpeed, (speed > targetSpeed ? SprintBraking : SprintPull + TransferBoostPull * boost) * dt);
		}

		private void DriveCombat(float dt, float roadSpeed, float targetSpeed)
		{
			CombatRoadSpeed = roadSpeed;
			CombatTargetSpeed = targetSpeed;
			float braking = targetSpeed < roadSpeed ? ChaseBraking : RoadBraking;
			Speed = MoveToward(Speed, targetSpeed, (targetSpeed < Speed ? braking : ChaseAcceleration) * dt);
			Distance += Speed * dt;
		}

		private float RoadSpeed(float distance, float straightSpeed, float braking, float cornerAcceleration = CornerAcceleration)
		{
			float limitSquared = straightSpeed * straightSpeed;
			// v² = a × radius in the bend, plus the speed the truck can shed before it reaches that point.
			for (float ahead = 0f; ahead <= 450f && 2f * braking * ahead <= limitSquared; ahead += RoadProbeStep)
			{
				float bendSquared = cornerAcceleration * course.CornerRadius(distance + ahead);
				limitSquared = Math.Min(limitSquared, bendSquared + 2f * braking * ahead);
			}
			return (float)Math.Sqrt(limitSquared);
		}

		/// <summary>Out of combat: drive on at <paramref name="targetSpeed"/> with the doors shut, whatever the cars behind do.</summary>
		private void DriveOn(float dt, float targetSpeed, float boost)
		{
			Door = Math.Max(0f, Door - 3f * dt);
			targetSpeed = RoadSpeed(Distance, targetSpeed + TransferBoostSpeed * boost, TransferBraking);
			float pull = TransferAcceleration + TransferBoostPull * boost;
			Speed = MoveToward(Speed, targetSpeed, (Speed > targetSpeed ? TransferBraking : pull) * dt);
			Distance += Speed * dt;
		}

		private bool DriveTransfer(float dt)
		{
			Door = Math.Max(0f, Door - 3f * dt);
			float remaining = Math.Max(0f, sprintGoal - Distance);
			float targetSpeed = RoadSpeed(Distance, Math.Min(TransferSpeed, (float)Math.Sqrt(2f * TransferBraking * remaining)), TransferBraking);
			float change = (Speed > targetSpeed ? TransferBraking : TransferAcceleration) * dt;
			Speed = MoveToward(Speed, targetSpeed, change);
			// Snap only the final fraction of a physics step so a slow approach cannot stall short of the mark.
			Distance = remaining <= Math.Max(Speed * dt, 0.05f) ? sprintGoal : Distance + Speed * dt;
			if (Distance < sprintGoal)
			{
				return false;
			}
			Speed = 0f;
			return Door == 0f;
		}

		private static float MoveToward(float from, float to, float step) => from + Math.Clamp(to - from, -step, step);
	}
}
