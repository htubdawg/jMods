using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Text;
using HalfGripTools;
using HarmonyLib;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// Runs the boss encounter: alone, or in a room as its host (the authority, <see cref="BossRoom"/>) or as a follower that shows
	/// the host's fight and sends it this machine's hits.
	/// </summary>
	internal sealed class BossChase : MonoBehaviour
	{
		private enum Role { Solo, Host, Follower }

		private const float ShotDamageScale = 0.34f;
		private const float RamDamageScale = 0.5f;
		private const float RamCooldown = 0.75f;
		private static BossChase current;

		private BossBrain brain;
		private readonly List<float> pack = new List<float>(TestRoute.GridSize);
		private readonly StringBuilder healthBar = new StringBuilder();
		private TrackManager manager;
		private ChasePath path;
		private BossTruck truck;
		private readonly ChaseBarrel[] barrels = new ChaseBarrel[2];
		private ChaseBarrel barrel => barrels[0];
		private ChaseBarrel secondBarrel => barrels[1];
		private BossBrain.Throw pairedKind;
		/// <summary>The paired barrel's launch on the race clock (negative: none due) and its attack number.</summary>
		private float secondLaunchAt = -1f;
		private int secondLaunchSeq;
		private ChaseEffects effects;
		private TruckFinaleScene finale;
		private bool finaleExploded;
		private readonly Dictionary<int, float> nextResupplyClaim = new Dictionary<int, float>();
		private RoofMagic magic;
		private WorkshopAllies allies;
		private WorkshopProps props;
		private WorkshopRescue rescue;
		private RouteGuidance guidance;
		private readonly RunStats stats = new RunStats();
		private int? resultsRace;
		private readonly HashSet<EnemyController> wreckedAi = new HashSet<EnemyController>();
		private bool localFinished, localWrecked, aimedAtMe;
		private float dodgeAt = -1f, dodgeHp, nextResultSend;
		private WorkshopStage stage;
		private float specialTarget, specialLane, cutoffSweep;
		private float playerDistance;
		private Ram plow;
		private Collider plowBlade;
		private Spike spike;
		private bool equipmentFound;
		private float nextRam;
		private Vector3 ramApproach;
		private readonly Dictionary<ulong, float> peerWheelRams = new Dictionary<ulong, float>();
		private bool active;
		private string boardText;
		private int shownHealth = -1;
		private int registeredCars = 1;
		private BossBrain.State shownPhase;
		private BossBrain.Zone shownZone;
		private Role role;
		private float nextState, nextHello;
		private bool haveState, roomWarned;
		private float stateClock = float.NegativeInfinity;
		private BossBrain.State sentPhase;
		private BossBrain.Zone sentZone;
		private int sentForks, sentField;
		private bool sentCoverCast;
		private PhaseTow phaseTow;
		private PhaseFlight[] phaseFlights;
		private int shotId;
		private readonly ShotPuff[] pendingShotPuffs = new ShotPuff[128];
		private readonly HashSet<(ulong Peer, int Id)> peerShots = new HashSet<(ulong, int)>();

		private struct ShotPuff
		{
			internal int Id;
			internal float Until;
			internal GameObject Prefab;
			internal Vector3 Point, Direction;
		}
		private BossBrain.Zone localTow, sentTow;
		private float sentTowRelease, localTowProgress;
		/// <summary>The current attack's number: the host counts them, a follower keeps the last it was sent.</summary>
		private int attackSeq;
		private readonly List<Human> humans = new List<Human>(TestRoute.GridSize);
		private readonly List<EnemyController> standIns = new List<EnemyController>(TestRoute.GridSize);
		private readonly List<EnemyController> realCars = new List<EnemyController>(TestRoute.GridSize);
		private readonly Dictionary<Transform, float> cutoffEncounters = new Dictionary<Transform, float>();
		private readonly List<Transform> expiredCutoffEncounters = new List<Transform>();
		private readonly Dictionary<ulong, (float Distance, float Expires)> remoteCatchups = new();
		private bool localCatchup;
		private float nextPaceLog;

		/// <summary>Another player's car as the host sees it (the Multiplayer mod's stand-in), measured along the road.</summary>
		private struct Human
		{
			internal EnemyController Car;
			internal float Distance, Speed, Lateral, SideSpeed;
			internal Vector3 Position, WorldVelocity;
			internal bool Seen, OnRoad, InPhaseFlight;
			/// <summary>The player's room id (<c>RemoteCar.PeerId</c>), the sender of their hit claims: the Yeti's threat names them by it.</summary>
			internal ulong Peer;
		}

		/// <summary>Whom each attack is aimed at (<see cref="Threat"/>), on the machine that decides the fight.</summary>
		private Threat threat;
		private readonly List<ulong> threatCandidates = new List<ulong>(TestRoute.GridSize);

		/// <summary>A hit from no human (the AI teammates): it counts against the Yeti, not in his threat.</summary>
		private const ulong NoHuman = ulong.MaxValue;

		/// <summary>This machine's driver in the threat book: its room id, or 0 alone.</summary>
		private static ulong LocalHuman => Net.InRoom ? Net.LocalId : 0UL;

		private static System.Reflection.FieldInfo peerIdField;
		private static bool peerIdLooked;

		/// <summary>The Multiplayer mod's room id for a stand-in (internal <c>RemoteCar.PeerId</c>, read by name), or <see cref="NoHuman"/>.</summary>
		private static ulong PeerOf(EnemyController car)
		{
			try
			{
				Component remote = car.GetComponent("RemoteCar");
				if (remote == null)
				{
					return NoHuman;
				}
				if (!peerIdLooked)
				{
					peerIdLooked = true;
					peerIdField = AccessTools.Field(remote.GetType(), "PeerId");
					if (peerIdField == null)
					{
						Mod.Log.LogWarning("Santa's Workshop: the Multiplayer mod's RemoteCar has no PeerId; the Yeti spreads his attacks evenly.");
					}
				}
				return peerIdField?.GetValue(remote) is ulong id ? id : NoHuman;
			}
			catch (Exception e)
			{
				Mod.Info("Workshop threat: no peer id for a stand-in: " + e.Message);
				return NoHuman;
			}
		}

		/// <summary>The Arctic finale plays unless this machine's chase is still on or the Yeti got away. Rooms without a local fight get it.</summary>
		internal static bool FinaleAllowed => current == null ||
			(current.brain.Phase == BossBrain.State.Cleared && !current.phaseTow.Active(current.Clock));

		/// <summary>The local truck's tractor distance, or NaN where this machine runs no chase (the Arctic ice wall reads it).</summary>
		internal static float TruckDistance => current != null && current.active ? current.brain.Distance : float.NaN;

		/// <summary>This machine runs a chase now (the reindeer rescue goes with it).</summary>
		internal static bool Running => current != null && current.active;
		internal static bool ShowRouteGuidance => Running && current.manager.raceStarted && !current.rescue.PlayerInTow &&
			(current.role != Role.Follower || current.haveState);

		/// <summary>
		/// Alone, or a room's host: the fight is decided here. A room's follower needs the room's channel to show the host's fight;
		/// without it there is no chase on that machine.
		/// </summary>
		private static Role RoleHere(out bool supported)
		{
			supported = true;
			if (!Net.InRoom)
			{
				return Role.Solo;
			}
			if (Mod.Wire == null)
			{
				supported = Net.IsHost && Net.Players.Count <= 1;
				return Role.Solo;
			}
			return Net.IsHost ? Role.Host : Role.Follower;
		}

		internal static void Place(Transform course, TrackManager manager, ChasePath path, Shader shader, int floorLayer, string folder, TestRoute.Surface road)
		{
			Role role = RoleHere(out bool supported);
			if (!supported)
			{
				Mod.Log.LogWarning("The Workshop chase needs the room's channel in a room with more than one human: no chase on this machine.");
				return;
			}

			GameObject encounter = new GameObject("Workshop chase");
			encounter.transform.SetParent(course, false);
			BossChase chase = encounter.AddComponent<BossChase>();
			try
			{
				chase.manager = manager;
				chase.path = path;
				chase.role = role;
				ulong seed = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0);
				chase.brain = new BossBrain(chase.path.Course, seed, Mod.HealthScale.Value, Mod.TruckSpeed.Value);
				chase.threat = new Threat(seed);
				chase.playerDistance = path.Project(manager.playerCarController.transform.position, 0f);
				chase.truck = BossTruck.Create(encounter.transform, shader, folder, floorLayer, manager.playerCarController.rb,
					simulateTrailer: role != Role.Follower);
				chase.truck.TruckContact = chase.OnTruckContact;
				chase.effects = encounter.AddComponent<ChaseEffects>();
				chase.effects.Build(shader, manager, chase.truck.Tractor, chase.truck.RoofHand, chase.truck.RoofCoverAnchor);
				chase.finale = encounter.AddComponent<TruckFinaleScene>();
				chase.finale.Build(path, folder, shader, chase.effects, road);
				chase.effects.Finale = chase.finale;
				chase.magic = encounter.AddComponent<RoofMagic>();
				chase.magic.Build(shader, chase.effects, chase.path);
				for (int slot = 0; slot < chase.barrels.Length; slot++)
				{
					ChaseBarrel thrown = encounter.AddComponent<ChaseBarrel>();
					chase.barrels[slot] = thrown;
					thrown.Build(chase.path, shader, floorLayer, chase.effects, slot);
					thrown.Taken = () => chase.AmmoTaken(thrown.Seq);
					thrown.AmmoBlast = chase.ApplyAmmoBlast;
					thrown.ExplosiveBlast = chase.ApplyExplosiveBlast;
					thrown.Burst = (kind, at) => chase.SendBurst(thrown, kind, at);
					// Each barrel has its own body and holder.
					thrown.Room = role != Role.Solo;
					thrown.Local = Net.LocalId;
					thrown.Host = Net.HostId;
				}
				chase.props = encounter.AddComponent<WorkshopProps>();
				chase.props.Build(shader, floorLayer, chase.truck, chase.brain, authority: role != Role.Follower);
				chase.rescue = encounter.AddComponent<WorkshopRescue>();
				chase.rescue.Setup(manager, path, shader, chase.truck, chase.TowLimit, chase.SetReleasedDistance);
				chase.guidance = encounter.AddComponent<RouteGuidance>();
				chase.guidance.Build(path, shader);
				chase.stats.Get(LocalHuman, true, role == Role.Solo ? "You" : LocalName());
				chase.allies = role == Role.Follower ? null : new WorkshopAllies(chase.path, chase.brain, chase.truck, chase.barrels, chase.effects, seed);
				WorkshopAllies allies = chase.allies;
				if (allies != null)
				{
					allies.Magic = chase.magic;
				}
				chase.truck.Pose(chase.path, chase.brain, initial: true);
				chase.stage = PlaceStage(encounter.transform, path, chase.truck, shader);
				chase.active = true;
				current = chase;
				chase.resultsRace = WorkshopResults.BeginRoom(chase.stats, LocalHuman);
				if (role == Role.Follower)
				{
					chase.SendHello();
				}
				Mod.Info($"Built the Santa's Workshop Yeti chase as {role} (barrel seed {seed}, CFG health scale {chase.brain.ConfigScale}).");
			}
			catch (Exception e)
			{
				encounter.SetActive(false);
				Object.Destroy(encounter);
				Mod.Log.LogWarning("Could not build the Santa's Workshop chase: " + e);
			}
		}

		private static WorkshopStage PlaceStage(Transform encounter, ChasePath path, BossTruck truck, Shader shader)
		{
			GameObject hall = new GameObject("Santa's Workshop interior");
			hall.transform.SetParent(encounter, false);
			try
			{
				WorkshopStage stage = hall.AddComponent<WorkshopStage>();
				stage.Build(path, truck, shader);
				return stage;
			}
			catch (Exception e)
			{
				hall.SetActive(false);
				Object.Destroy(hall);
				Mod.Log.LogWarning("Could not build the Workshop interior: " + e);
				return null;
			}
		}

		/// <summary>Draws the truck between physics steps the way the player's car is drawn (<see cref="BossTruck.Render"/>).</summary>
		private void LateUpdate()
		{
			if (!active || truck == null || !truck.gameObject.activeSelf)
			{
				return;
			}
			try
			{
				Rigidbody body = manager.playerCarController != null ? manager.playerCarController.rb : null;
				truck.Render(body != null ? body.interpolation : RigidbodyInterpolation.Interpolate);
				if (brain.RoofExposed && Mod.Verbose?.Value == true && Time.unscaledDeltaTime >= 0.05f &&
					Time.unscaledTime >= nextRoofFrameLog)
				{
					nextRoofFrameLog = Time.unscaledTime + 1f;
					Mod.Info($"Workshop slow roof frame: t={Clock:0.00}s frame={Time.unscaledDeltaTime * 1000f:0.0}ms " +
						$"cover={brain.RoofCover} roadWalls={magic.ActiveWalls} cloud={effects.IceCloudActive} attack={brain.Attack}.");
				}
			}
			catch (Exception e)
			{
				if (!renderWarned)
				{
					renderWarned = true;
					Mod.Log.LogWarning("Santa's Workshop could not draw the truck between physics steps: " + e.Message);
				}
			}
		}

		private bool renderWarned, stepWarned, resultsWarned, endWarned;

		/// <summary>Log a failure in one part of the physics step once; the rest of the step still runs.</summary>
		private static void WarnOnce(ref bool warned, string what, Exception e)
		{
			if (!warned)
			{
				warned = true;
				Mod.Log.LogWarning($"Santa's Workshop {what}: {e}");
			}
		}
		private float nextRoofFrameLog;

		private void FixedUpdate()
		{
			if (!active)
			{
				return;
			}
			try
			{
				truck.ToStep();
			}
			catch (Exception e)
			{
				WarnOnce(ref stepWarned, "could not restore the truck's physics pose", e);
			}
			ReadRoom();
			try
			{
				TrackResults();
			}
			catch (Exception e)
			{
				WarnOnce(ref resultsWarned, "could not update the results", e);
			}
			try
			{
				// The host's own finish ends the race for its car only: the Multiplayer mod keeps the scene running until every player
				// is over the line, and those players' fight is the host's (it alone sends the state).
				localDone = role == Role.Host && manager.raceStarted && RaceTracker.Ended && !GameManager.raceOver && OthersRacing();
				if (!manager.raceStarted || ((RaceTracker.Ended || GameManager.raceOver) && !localDone))
				{
					effects.ClearDriverView();
					EndRam();
					if (carriedOn)
					{
						EndRoomFight();
					}
					return;
				}
				if (localDone && !carriedOn)
				{
					carriedOn = true;
					effects.ClearDriverView();
					if (ramTarget == LocalHuman)
					{
						EndRam();
					}
					Mod.Info("Workshop room: the host finished; its chase carries on for the players still driving.");
				}
			}
			catch (Exception e)
			{
				WarnOnce(ref endWarned, "could not wind down at the race's end", e);
				return;
			}

			try
			{
				Drive(Time.fixedDeltaTime);
				SendState();
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("Santa's Workshop stopped the chase: " + e);
				gameObject.SetActive(false);
			}
		}

		private void Drive(float dt)
		{
			CarControllerNew player = manager.playerCarController;
			CarLink vulnerablePlayer = rescue.PlayerInTow || localDone ? null : manager.playerCarlink;
			Vector3 position = player.transform.position;
			// Projections without a history of their own pick the lap nearest the truck.
			path.Reference = brain.Distance - 60f;
			if (!rescue.PlayerInTow)
			{
				playerDistance = path.Project(position, playerDistance);
			}
			var axis = path.Sample(playerDistance);
			float playerSpeed = player.rb == null ? 0f : Vector3.Dot(player.rb.linearVelocity, axis.Forward);
			float lateral = Vector3.Dot(position - axis.Point, Vector3.Cross(Vector3.up, axis.Forward));
			bool driving = vulnerablePlayer != null && vulnerablePlayer.hp > 0f && player.rb != null && !player.rb.isKinematic;
			bool onRoad = Mathf.Abs(lateral) <= TestRoute.HalfWidth && Mathf.Abs(position.y - axis.Point.y) < 4.5f;
			bool follower = role == Role.Follower;
			if (driving && (!follower || haveState) && brain.Fighting && !brain.Launching &&
				path.Course.NeedsCatchup(brain.Distance, playerDistance) && rescue.BeginCatchup(player, playerDistance, TowLimit()))
			{
				localCatchup = true;
				driving = false;
				vulnerablePlayer = null;
				SendCatchup(BossRoom.CatchupStarted);
				TextController.EnqueueRandomText(1.2f, "REINDEER TOW BACK TO THE PACK");
			}
			float lead = FrontPassLead(playerDistance);
			if (follower ? ObserveFrontRam(lead, driving) : DecideRam(lead, driving, onRoad))
			{
				TextController.EnqueueRandomText(1.15f, "TRUCK RAM INCOMING! BRAKE NOW");
			}

			BossBrain.Throw previous = brain.Attack;
			float previousAttackTime = brain.AttackTime;
			BossBrain.State state = brain.Phase;
			BossBrain.Zone zone = brain.CurrentZone;
			BossBrain.Throw release;
			if (follower)
			{
				if (remoteCatchups.Count != 0)
				{
					SplitStandIns();
					MeasureHumans(dt);
				}
				MovePhaseTow(dt);
				release = brain.FollowTick(dt);
				if (!haveState && Time.realtimeSinceStartup >= nextHello)
				{
					SendHello();
				}
			}
			else
			{
				float leader = SamplePack(dt);
				PlanPhaseTow(leader, dt);
				MovePhaseTow(dt);
				bool finishingTow = phaseTow.Drivers != null && localTow == phaseTow.Destination && localTowProgress < 1f;
				bool towing = phaseTow.Active(Clock) || finishingTow;
				if (!towing && phaseTow.Drivers != null && brain.Phase == BossBrain.State.Sprinting)
				{
					// This tick sampled the drivers before they were placed in their grid slots.
					leader = Mathf.Max(leader, brain.ZoneStart(phaseTow.Destination));
				}
				var (focus, focusSpeed) = Focus(playerDistance, playerSpeed);
				if (!towing)
				{
					StartCutoff(driving && onRoad ? player.rb : null);
				}
				AttackCue brake = towing ? default : StartBrakeCheck(driving && onRoad, position, playerSpeed, lateral);
				float paceDistance = brain.Distance;
				release = brain.Tick(dt, leader, focus, focusSpeed, transferReady: !towing);
				LogCombatPace(paceDistance);
				if (brake.Kind == BossBrain.Throw.BrakeCheck && brain.Attack == brake.Kind)
				{
					attackSeq = (attackSeq + 1) & (BossRoom.SecondBarrelBit - 1);
					brake.Seq = attackSeq;
					brake.Start = Clock - brain.AttackTime;
					BroadcastAttack(brake);
				}
			}
			effects.SetDriverIce(LocalFreeze, position);
			guidance.UpdateGates();
			guidance.PointDriver(player.transform, playerDistance, playerSpeed);
			props.Tick(Clock);
			bool wrecked = brain.Phase is BossBrain.State.TruckCrash or BossBrain.State.Cleared;
			bool visible = !brain.TruckGone || wrecked;
			if (wrecked)
			{
				Vector3 hitch = follower ? new Vector3(remoteRam.HitchPitch, remoteRam.HitchYaw, remoteRam.HitchRoll) : truck.HitchAngles;
				truck.PoseWreck(wreck, Mathf.Min(brain.CrashAge, BossBrain.CrashDuration), hitch);
			}
			else if (visible)
			{
				// The ram's swerve: worked out where the fight is decided and sent with the state, so every machine draws it.
				if (!follower)
				{
					ramLane = RamLane(lateral);
				}
				bool ramming = follower ? remoteRam.RamActive : brain.FrontRamActive && ramTarget != NoHuman;
				truck.Pose(path, brain, follower ? remoteRam.RamLane : ramLane, dt, ramming: ramming, cutoffSweep: cutoffSweep,
					remoteHitch: new Vector3(remoteRam.HitchPitch, remoteRam.HitchYaw, remoteRam.HitchRoll));
			}
			if (visible != truck.gameObject.activeSelf)
			{
				truck.gameObject.SetActive(visible);
			}
			effects.PoseRoofBarrier(brain, truck);
			effects.Nitro(visible && phaseTow.Drivers != null ? brain.TransferBoost(phaseTow.TruckStart) : 0f);
			stage?.Tick(dt, playerDistance, brain);
			if (!brain.TruckGone && brain.RoofDefeated)
			{
				truck.FallRoofYeti(brain.Speed, dt);
			}
			TickFinale(driving ? vulnerablePlayer : null, player);
			effects.Tick(dt);
			LaunchSecondBarrel();
			if (brain.Fighting)
			{
				bool boltInFlight = magic.BoltInFlight;
				magic.Tick(dt, player, driving ? vulnerablePlayer : null, follower ? null : realCars);
				if (boltInFlight && !magic.BoltInFlight)
				{
					barrel.EndWarning();
				}
				// The Workshop Yeti rides the roof through the finale (seated at once on a machine that missed his leap).
				if (brain.TwoYeti && !truck.RoofSeated && (stage == null || !stage.Playing))
				{
					truck.SeatRoofYeti();
				}
				if (!follower && previous == BossBrain.Throw.None &&
					brain.Attack is not (BossBrain.Throw.None or BossBrain.Throw.Cutoff or BossBrain.Throw.BrakeCheck))
				{
					StartAttack(playerSpeed, lateral);
				}
				float breathCue = brain.Attack == BossBrain.Throw.FrostBolt ? 0.35f : 0.62f;
				if ((brain.Attack == BossBrain.Throw.Snow || brain.Attack == BossBrain.Throw.FrostBolt) &&
					previousAttackTime < breathCue && brain.AttackTime >= breathCue)
				{
					effects.FrostBreath(brain.Attack == BossBrain.Throw.FrostBolt ? truck.RoofMouth : truck.FrostBreath, truck.Rearward);
				}
				if (release != BossBrain.Throw.None)
				{
					ReleaseAttack(release, lateral, driving && onRoad);
				}
				foreach (ChaseBarrel thrown in barrels)
				{
					thrown.Tick(dt, player, vulnerablePlayer, playerDistance);
					TakeBarrelIfTouching(thrown);
				}
				SendBarrels();
				if (allies != null)
				{
					bool windingUpAmmo = brain.Attack == BossBrain.Throw.AmmoRoll ||
						(BossBrain.IsBarrel(brain.Attack) && pairedKind == BossBrain.Throw.AmmoRoll);
					float untilThrow = windingUpAmmo && brain.AttackTime < BossBrain.UnderhandRelease
						? BossBrain.UnderhandRelease - brain.AttackTime : float.NaN;
					allies.CollectAmmo(untilThrow);
				}
				if (vulnerablePlayer != null)
				{
					CheckRam(player);
				}
			}
			else if (state != brain.Phase)
			{
				ClearBarrels();
				effects.Clear();
				magic.Clear();
			}
			if (allies != null)
			{
				float allyDamage = allies.Attack();
				EnemyController shooter = allies.LastShooter;
				if (shooter != null && ApplyHit(allyDamage, NoHuman, out float applied))
				{
					RunStats.Row row = AiRow(shooter);
					row.Damage += applied;
					Mod.Info($"Workshop ally {row.Name} dealt {applied:0.00} damage ({row.Damage:0.00} total).");
				}
			}
			if (state != brain.Phase || zone != brain.CurrentZone)
			{
				Mod.Info($"Workshop chase: {zone}/{state} to {brain.CurrentZone}/{brain.Phase} at {brain.Distance:0} units.");
			}
		}

		private void TickFinale(CarLink vulnerable, CarControllerNew player)
		{
			finale.Resupply(brain);
			finale.Ice(brain, truck, Clock, role != Role.Follower);
			if (brain.Phase == BossBrain.State.TruckCrash && !finaleExploded)
			{
				finaleExploded = true;
				Vector3 origin = new Vector3(wreck.X, wreck.Y, wreck.Z);
				effects.Explosion(origin + Vector3.up * 5f, origin, 48f);
			}
			if (!brain.TruckTarget)
			{
				return;
			}
			for (int wave = 0; wave < brain.ResupplyWaves.Count; wave++)
			{
				int first = brain.ResupplyWaves[wave].Index * TruckFinaleRules.GiftsPerWave;
				for (int i = first; i < first + TruckFinaleRules.GiftsPerWave; i++)
				{
					if (vulnerable != null && !rescue.PlayerInTow && finale.NearGift(brain, i, player.rb.position, 5.5f))
					{
						if (role != Role.Follower && BarrelAmmo.Refill(vulnerable, null, out _) > 0)
						{
							brain.CollectGift(i);
							TextController.EnqueueRandomText(0.75f, Loc.T("Ammo!"));
							continue;
						}
						if (role == Role.Follower && (!nextResupplyClaim.TryGetValue(i, out float nextClaim) || Clock >= nextClaim) && BarrelAmmo.CanRefill(vulnerable))
						{
							nextResupplyClaim[i] = Clock + 0.55f;
							Mod.Wire.SendToHost(BossRoom.Resupply(i));
						}
					}
					if (role == Role.Follower)
					{
						continue;
					}
					foreach (EnemyController ally in realCars)
					{
						CarControllerNew car = ally.carController;
						if (ally.alive && car != null && car.rb != null && !rescue.InTow(car) &&
							finale.NearGift(brain, i, car.rb.position, 5.5f) && allies.RefillFromGift(ally))
						{
							brain.CollectGift(i);
							break;
						}
					}
				}
			}
		}

		private void ReceiveResupply(int index, ulong from, byte[] message)
		{
			if (role == Role.Host)
			{
				foreach (Human human in humans)
				{
					if (human.Peer == from && human.Seen && human.Car != null &&
						finale.NearGift(brain, index, human.Car.transform.position, 26f))
					{
						brain.CollectGift(index);
						Mod.Wire.Send(message, from);
						return;
					}
				}
			}
			else if (role == Role.Follower && from == Net.HostId && nextResupplyClaim.Remove(index))
			{
				brain.CollectGift(index);
				CarLink link = manager.playerCarlink;
				if (link != null && link.hp > 0f && BarrelAmmo.Refill(link, null, out _) > 0)
				{
					TextController.EnqueueRandomText(0.75f, Loc.T("Ammo!"));
				}
			}
		}

		private float TowLimit() => brain.TruckGone ? float.PositiveInfinity
			: TowRules.TrailingLimit(brain.Distance, path.Project(truck.RearPoint, brain.Distance - BossBrain.TrailerClearance));

		/// <summary>Reserve the next exit on the host and give everyone a predictable grid and release clock.</summary>
		private void PlanPhaseTow(float leader, float dt)
		{
			BossBrain.Zone destination = brain.Phase switch
			{
				BossBrain.State.Sprinting => brain.CurrentZone + 1,
				BossBrain.State.Cleared => BossBrain.Zone.ArcticExit,
				_ => BossBrain.Zone.ArcticStart,
			};
			if (destination == BossBrain.Zone.ArcticStart)
			{
				return;
			}
			if (phaseTow.Destination != destination)
			{
				if (float.IsPositiveInfinity(brain.ZoneStart(destination)))
				{
					// The next undecided fork is the exit. A lap already committed remains part of the tow route.
					brain.Course.Decide(true);
				}
				var peers = new List<ulong>(TowRules.TransferSlots) { Net.LocalId };
				foreach (Human human in humans)
				{
					if (human.Peer != 0UL && !peers.Contains(human.Peer) && peers.Count < TowRules.TransferSlots)
					{
						peers.Add(human.Peer);
					}
				}
				peers.Sort(1, peers.Count - 1, Comparer<ulong>.Default);
				float start = brain.ZoneStart(destination);
				float frontLimit = TowLimit();
				phaseTow = new PhaseTow
				{
					Destination = destination, Drivers = peers.ToArray(), TruckStart = brain.Distance,
					TruckReady = Mathf.Max(brain.Distance + 1f,
						start + (destination == BossBrain.Zone.Workshop ? WorkshopStageLayout.TowTruckLead : TowRules.TruckReadyGap)),
					Begin = Clock,
					PackStart = Math.Min(float.IsNegativeInfinity(leader) ? playerDistance : leader,
						Math.Min(frontLimit, brain.TruckGone ? TowRules.RewardApproach(start) : TowRules.AirApproach(start))),
				};
				if (brain.TruckGone)
				{
					PlanRewardFormation(start, frontLimit);
					TextController.EnqueueRandomText(1.5f, "CHASE CLEARED");
				}
				else
				{
					float span = Vector3.Distance(path.Sample(phaseTow.PackStart).Point, path.Sample(TowRules.AirApproach(start)).Point);
					phaseTow.CruiseTime = Mathf.Max(TowRules.AirCruiseTime(span), brain.TowArrivalTime(phaseTow.TruckReady, dt) + 0.45f);
					phaseTow.Pickups = PlanFlightPickups();
				}
			}
			if (phaseTow.Release == 0f && brain.Distance >= phaseTow.TruckReady)
			{
				phaseTow.ScheduleLanding(brain.Distance, Clock, AirLandingClear(brain.ZoneStart(destination)));
			}
		}

		private TowRules.FlightPickup?[] PlanFlightPickups()
		{
			var pickups = new TowRules.FlightPickup?[TowRules.TransferSlots];
			if (!localDone)
			{
				pickups[0] = rescue.CaptureFlightPickup(manager.playerCarController);
			}
			for (int slot = 1; slot < phaseTow.Drivers.Length; slot++)
			{
				foreach (Human human in humans)
				{
					if (human.Peer == phaseTow.Drivers[slot] && human.Car != null)
					{
						pickups[slot] = rescue.CaptureFlightPickup(human.Car.carController, human.WorldVelocity);
						break;
					}
				}
			}
			int ai = phaseTow.Drivers.Length;
			foreach (EnemyController ally in realCars)
			{
				if (ai >= pickups.Length)
				{
					break;
				}
				if (ally.alive || role == Role.Solo)
				{
					pickups[ai++] = rescue.CaptureFlightPickup(ally.carController);
				}
			}
			return pickups;
		}

		private bool AirLandingClear(float grid)
		{
			float frontLimit = TowLimit();
			if (frontLimit < grid)
			{
				return false;
			}
			Vector3 rear = truck.RearPoint;
			Vector3 forward = truck.RearForward;
			for (int slot = 0; slot < TowRules.TransferSlots; slot++)
			{
				var spot = TowRules.TransferSlot(grid, slot);
				Vector3 finish = path.Sample(spot.Distance, spot.Lane).Point - rear;
				Vector3 approach = path.Sample(spot.Distance - (grid - TowRules.AirApproach(grid)), spot.Lane).Point - rear;
				if (!TowRules.ClearOfRear(finish.x, finish.z, forward.x, forward.z) ||
					!TowRules.ClearOfRear(approach.x, approach.z, forward.x, forward.z))
				{
					return false;
				}
			}
			return true;
		}

		private void PlanRewardFormation(float grid, float frontLimit)
		{
			var starts = new (float Distance, float Lane, float Speed, float SideSpeed)?[TowRules.TransferSlots];
			if (!localDone)
			{
				starts[0] = FormationStart(manager.playerCarController, playerDistance, frontLimit, 0);
			}
			for (int slot = 1; slot < phaseTow.Drivers.Length; slot++)
			{
				foreach (Human human in humans)
				{
					if (human.Peer == phaseTow.Drivers[slot] && human.Car != null)
					{
						starts[slot] = FormationStart(human.Car.carController, human.Distance, frontLimit, slot, (human.Speed, human.SideSpeed));
						break;
					}
				}
			}
			int ai = phaseTow.Drivers.Length;
			foreach (EnemyController ally in realCars)
			{
				if (ai >= starts.Length)
				{
					break;
				}
				if (ally.alive || role == Role.Solo)
				{
					starts[ai] = FormationStart(ally.carController, allies.DistanceOf(ally), frontLimit, ai);
					ai++;
				}
			}
			phaseTow.Lifts = TowRules.FormationLifts(starts);
			float approach = TowRules.RewardApproach(grid);
			float front = float.NegativeInfinity;
			for (int slot = 0; slot < starts.Length; slot++)
			{
				if (starts[slot] is { } pickup)
				{
					float rowStart = pickup.Distance - TowRules.TransferSlot(0f, slot).Distance;
					front = Math.Max(front, rowStart);
				}
			}
			if (!float.IsNegativeInfinity(front))
			{
				phaseTow.PackStart = Math.Min(approach, front);
			}
			// Time the moving formation from where it starts. Cars farther back merge into it during pickup.
			float span = approach - phaseTow.PackStart;
			float cruise = TowRules.RewardCruiseTime(span);
			phaseTow.Release = phaseTow.Begin + cruise + TowRules.ReleaseLead;
			Mod.Info($"Workshop Arctic tow: {phaseTow.Begin:0.00}s pickup span {span:0.0}, cruise {cruise:0.00}s, release {phaseTow.Release:0.00}s.");
		}

		private (float Distance, float Lane, float Speed, float SideSpeed)? FormationStart(CarControllerNew car, float distance,
			float frontLimit, int slot, (float Forward, float Side)? remoteVelocity = null)
		{
			if (car == null || car.rb == null || float.IsInfinity(distance) || float.IsNaN(distance))
			{
				return null;
			}
			var route = path.Course.RewardTowFrom(distance);
			distance = route.PickupDistance;
			var road = path.Sample(distance, tow: route);
			Vector3 offset = car.rb.position - road.Point;
			Vector3 right = Vector3.Cross(Vector3.up, road.Forward);
			float along = distance + Vector3.Dot(offset, road.Forward);
			var (speed, sideSpeed) = remoteVelocity ?? (Vector3.Dot(car.rb.linearVelocity, road.Forward), Vector3.Dot(car.rb.linearVelocity, right));
			return along > frontLimit
				? (TowRules.LimitTransferDistance(along, frontLimit, slot), TowRules.TransferSlot(0f, slot).Lane, speed, 0f)
				: (along, Vector3.Dot(offset, right), speed, sideSpeed);
		}

		private PhaseFlight GetPhaseFlight(CarControllerNew car, float grid, int slot, bool reward)
		{
			if (reward)
			{
				return null;
			}
			PhaseFlight flight = phaseFlights?[slot];
			return flight ?? (rescue.CaptureFlightPickup(car) is { } pickup ? path.PlanFlight(pickup, grid, slot, phaseTow.FlightTime) : null);
		}

		private float towClock;

		private void MovePhaseTow(float dt)
		{
			if (phaseTow.Drivers == null)
			{
				if (role != Role.Solo) rescue.ShowRemoteTeams(false, role == Role.Follower, float.PositiveInfinity, RemoteCatchup);
				return;
			}
			float raceClock = Clock;
			bool activeTow = phaseTow.Active(raceClock);
			// Follow the shared race clock, but ease guest clock corrections so they don't move the whole tow in a single step.
			float clock = role == Role.Follower && localTow == phaseTow.Destination
				? Mathf.MoveTowards(towClock + dt, raceClock, dt * 0.25f) : raceClock;
			towClock = clock;
			float frontLimit = TowLimit();
			bool reward = phaseTow.Destination == BossBrain.Zone.ArcticExit && brain.TruckGone;
			float grid = brain.ZoneStart(phaseTow.Destination);
			float progress = reward ? TowRules.RewardProgress(phaseTow.Begin, phaseTow.Release, clock)
				: phaseTow.AirProgress(clock);
			if (localTow != phaseTow.Destination && activeTow)
			{
				localTow = phaseTow.Destination;
				localTowProgress = 0f;
				phaseFlights = reward || phaseTow.Pickups == null ? null : path.PlanFlights(phaseTow.Pickups, grid, phaseTow.FlightTime);
				EndRam();
				int slot = Array.IndexOf(phaseTow.Drivers, Net.LocalId);
				if (slot >= 0 && !localDone)
				{
					var car = manager.playerCarController;
					rescue.BeginTransfer(car, null, playerDistance, slot, frontLimit,
						GetPhaseFlight(car, grid, slot, reward), clock - phaseTow.Begin);
					TextController.EnqueueRandomText(1.2f, reward ? "TRUCK DESTROYED, TOWING TO EXIT" : "REINDEER TOW TO THE NEXT PHASE");
				}
				if (role != Role.Follower)
				{
					slot = phaseTow.Drivers.Length;
					foreach (EnemyController ally in realCars)
					{
						if (slot >= TowRules.TransferSlots)
						{
							break;
						}
						if (ally.alive || role == Role.Solo)
						{
							var car = ally.carController;
							rescue.BeginTransfer(car, ally, allies.DistanceOf(ally), slot, frontLimit,
								GetPhaseFlight(car, grid, slot, reward), clock - phaseTow.Begin);
							slot++;
						}
					}
				}
			}
			if (!reward && progress > TowRules.AirLandingStart)
			{
				float rollout = (1f - TowRules.AirLandingStart) * dt / TowRules.AirReleaseLead;
				progress = AirLandingClear(grid) ?
					Mathf.Min(progress, Mathf.Max(TowRules.AirLandingStart, localTowProgress) + rollout + 0.00001f)
					: TowRules.AirLandingStart;
			}
			localTowProgress = Mathf.Max(localTowProgress, progress);
			float formationFront = reward ? TowRules.RewardFormationFront(phaseTow.PackStart, grid, localTowProgress) : 0f;
			rescue.MoveTransfer(localTowProgress, dt, frontLimit, formationFront, phaseTow.Lifts, reward ? null : grid, clock - phaseTow.Begin);
			if (role != Role.Solo)
			{
				rescue.ShowRemoteTeams(localTow == phaseTow.Destination && localTowProgress < 1f, role == Role.Follower,
					reward ? frontLimit : float.PositiveInfinity, RemoteCatchup);
			}
		}

		/// <summary>
		/// The new attack: aimed at one of the human drivers close behind the truck (by <see cref="Threat"/>), shown here and sent to the
		/// room so every machine marks the same lane.
		/// </summary>
		private void StartAttack(float playerSpeed, float lateral)
		{
			attackSeq = (attackSeq + 1) & (BossRoom.SecondBarrelBit - 1);
			var cue = new AttackCue
			{
				Seq = attackSeq, Kind = brain.Attack, SecondBarrel = brain.SecondBarrel, Start = Clock - brain.AttackTime,
				TargetDistance = playerDistance, TargetSpeed = playerSpeed, TargetLateral = lateral,
			};
			// Owner's threat rule: about half the attacks go to whoever hurt him most lately, the rest spread, never one driver twice
			// running while another is in reach (Threat). Candidates in a fixed order: this machine's driver, then the stand-ins.
			bool localInReach = !localDone && !rescue.PlayerInTow && InReach(playerDistance);
			threatCandidates.Clear();
			if (localInReach)
			{
				threatCandidates.Add(LocalHuman);
			}
			foreach (Human human in humans)
			{
				if (human.Seen && InReach(human.Distance))
				{
					threatCandidates.Add(human.Peer);
				}
			}
			int pick = brain.CloseAttack ? CloseCandidate(localInReach) : threat.Pick(threatCandidates, brain.Elapsed);
			int chosen = pick;
			if (pick >= 0 && !(localInReach && pick-- == 0))
			{
				foreach (Human human in humans)
				{
					if (human.Seen && InReach(human.Distance) && pick-- == 0)
					{
						cue.TargetDistance = human.Distance;
						cue.TargetSpeed = human.Speed;
						cue.TargetLateral = human.Lateral;
						break;
					}
				}
			}
			if (threatCandidates.Count > 1 && chosen >= 0)
			{
				Mod.Info($"Workshop threat: attack {attackSeq} aimed at {threatCandidates[chosen]} of {threatCandidates.Count} in reach{(brain.CloseAttack ? " (tailgater)" : "")}.");
			}
			if (cue.Kind == BossBrain.Throw.IceWall)
			{
				float targetAtRelease = cue.TargetDistance + Mathf.Max(12f, cue.TargetSpeed * BossBrain.UnderhandRelease);
				float truckAtRelease = brain.Distance + brain.Speed * BossBrain.UnderhandRelease;
				cue.WallDistance = Mathf.Min(targetAtRelease + 25f, truckAtRelease - 75f);
			}
			BroadcastAttack(cue);
		}

		/// <summary>Search behind the actual trailer, even when the human furthest along the road has already passed it.</summary>
		private AttackCue StartBrakeCheck(bool driving, Vector3 position, float speed, float lateral)
		{
			if (!brain.CanBrakeCheck)
			{
				return default;
			}
			float best = driving ? truck.BrakeCheckScore(position, speed - brain.Speed) : float.PositiveInfinity;
			var cue = new AttackCue
			{
				Kind = BossBrain.Throw.BrakeCheck, TargetPeer = LocalHuman, TargetDistance = playerDistance,
				TargetSpeed = speed, TargetLateral = lateral,
			};
			foreach (Human human in humans)
			{
				if (!human.Seen || !human.OnRoad || human.Peer == NoHuman || human.Car == null)
				{
					continue;
				}
				float score = truck.BrakeCheckScore(human.Car.transform.position, human.Speed - brain.Speed);
				if (float.IsFinite(score) && (score < best || (score == best && human.Peer < cue.TargetPeer)))
				{
					best = score;
					cue.TargetPeer = human.Peer;
					cue.TargetDistance = human.Distance;
					cue.TargetSpeed = human.Speed;
					cue.TargetLateral = human.Lateral;
				}
			}
			return brain.TryBrakeCheck(best) ? cue : default;
		}

		/// <summary>Rank projected overlap before committing the truck to one side.</summary>
		private void StartCutoff(Rigidbody playerBody)
		{
			bool ready = brain.CanCutoff;
			if (!ready && cutoffEncounters.Count == 0)
			{
				return;
			}
			expiredCutoffEncounters.Clear();
			foreach (var encounter in cutoffEncounters)
			{
				if (encounter.Key == null || encounter.Value + 0.45f < brain.Elapsed) expiredCutoffEncounters.Add(encounter.Key);
			}
			foreach (Transform car in expiredCutoffEncounters) cutoffEncounters.Remove(car);
			float best = float.PositiveInfinity;
			Transform candidate = null;
			AttackCue cue = default;
			if (playerBody != null)
			{
				Consider(playerBody, playerDistance, LocalHuman);
			}
			foreach (Human human in humans)
			{
				if (human.Seen && human.OnRoad && human.Peer != NoHuman && human.Car != null)
				{
					Rank(human.Car.transform, human.Distance, human.Lateral, human.Speed, human.SideSpeed, human.Peer);
				}
			}
			foreach (EnemyController ally in realCars)
			{
				if (ally.alive && ally.carController != null)
				{
					Rigidbody body = ally.carController.rb;
					if (body != null && !body.isKinematic && !rescue.InTow(ally.carController))
					{
						Consider(body, allies.DistanceOf(ally), NoHuman);
					}
				}
			}
			if (candidate != null)
			{
				cutoffEncounters[candidate] = brain.Elapsed;
				if (brain.RollCutoff() && brain.TryCutoff(best)) SendCutoff(cue);
			}

			void Consider(Rigidbody body, float at, ulong peer)
			{
				var road = path.Sample(at);
				Vector3 right = Vector3.Cross(Vector3.up, road.Forward);
				float across = Vector3.Dot(body.position - road.Point, right);
				if (Mathf.Abs(body.position.y - road.Point.y) < 4.5f)
				{
					float along = Vector3.Dot(body.linearVelocity, road.Forward);
					Rank(body.transform, at, across, along, Vector3.Dot(body.linearVelocity, right), peer);
				}
			}

			void Rank(Transform car, float at, float across, float along, float acrossSpeed, ulong peer)
			{
				float lead = at - brain.Distance;
				if (cutoffEncounters.ContainsKey(car))
				{
					if (lead is >= -77f and <= 1f && Mathf.Abs(across) <= TestRoute.HalfWidth + 2f)
						cutoffEncounters[car] = brain.Elapsed;
					return;
				}
				if (!ready || (peer == NoHuman && brain.CurrentZone == BossBrain.Zone.ArcticStart && cue.TargetPeer != NoHuman && candidate != null)) return;
				if (Mathf.Abs(across) > TestRoute.HalfWidth)
				{
					return;
				}
				float score = brain.CutoffScore(lead, across, along - brain.Speed, acrossSpeed, out float sweep);
				if (float.IsFinite(score) && (score < best || (score == best && peer < cue.TargetPeer)))
				{
					best = score;
					candidate = car;
					cue = new AttackCue { TargetDistance = at, TargetLateral = sweep, TargetPeer = peer };
				}
			}
		}

		private void SendCutoff(AttackCue cue)
		{
			attackSeq = (attackSeq + 1) & (BossRoom.SecondBarrelBit - 1);
			cue.Seq = attackSeq;
			cue.Kind = BossBrain.Throw.Cutoff;
			cue.Start = Clock;
			BroadcastAttack(cue);
		}

		private void BroadcastAttack(AttackCue cue)
		{
			cue.Truck = brain.TruckTarget;
			WarnAttack(cue);
			if (role == Role.Host)
			{
				Mod.Wire.Send(BossRoom.Write(cue));
			}
		}

		// ---- the front-pass ram in a room ----------------------------------------------------------------------------

		/// <summary>Whom the current front-pass ram is on (<see cref="LocalHuman"/> for this machine's driver), or <see cref="NoHuman"/>.</summary>
		private ulong ramTarget = NoHuman;
		/// <summary>The ram's number: counted where it is decided, the last one seen on a follower.</summary>
		private int ramSeq;
		private float ramLane;
		private int sentRamSeq;
		private bool sentRamOn;
		private bool sawRamState;
		/// <summary>A follower's copy of the host's last state, for its ram fields.</summary>
		private BossSnapshot remoteRam;
		private TruckWreck wreck;
		/// <summary>Drivers who have had their ram on this pass (cleared once they drop behind the rig again).</summary>
		private readonly HashSet<ulong> passUsed = new HashSet<ulong>();
		private float LocalFreeze => ramTarget == LocalHuman && brain.Fighting
			? BossBrain.FrontFreeze(role == Role.Follower
				? remoteRam.RamAge + Mathf.Clamp(Clock - remoteRam.Clock, 0f, 0.15f) : brain.FrontRamAge)
			: 0f;

		private void EndRam()
		{
			brain.EndFrontRam();
			ramTarget = NoHuman;
		}

		/// <summary>
		/// The host picks a passing driver once per pass. Return true when this machine's driver is the target.
		/// </summary>
		private bool DecideRam(float localLead, bool driving, bool onRoad)
		{
			if (BossBrain.FrontPassCleared(localLead))
			{
				passUsed.Remove(LocalHuman);
			}
			foreach (Human human in humans)
			{
				if (human.Seen && BossBrain.FrontPassCleared(FrontPassLead(human.Distance)))
				{
					passUsed.Remove(human.Peer);
				}
			}
			if (ramTarget != NoHuman)
			{
				float lead = float.NegativeInfinity;
				if (ramTarget == LocalHuman)
				{
					lead = localLead;
				}
				else
				{
					foreach (Human human in humans)
					{
						if (human.Seen && human.Peer == ramTarget)
						{
							lead = FrontPassLead(human.Distance);
						}
					}
				}
				if (!brain.FrontRamActive || BossBrain.FrontPassCleared(lead) || (ramTarget == LocalHuman && !driving))
				{
					Mod.Info($"Workshop front pass: {Clock:0.00}s {brain.CurrentZone} ram {ramSeq} ended, target {ramTarget}, lead {lead:0.0}.");
					if (lead < 26f || lead > 90f) passUsed.Remove(ramTarget);
					EndRam();
				}
			}
			if (brain.FrontRamActive || BossBrain.IsTruckAttack(brain.Attack))
			{
				return false;
			}
			if (!passUsed.Contains(LocalHuman) && driving && onRoad && BossBrain.FrontPassWindow(localLead) && brain.BeginFrontPass())
			{
				passUsed.Add(LocalHuman);
				ramTarget = LocalHuman;
				ramSeq = (ramSeq + 1) & 0xFF;
				LogFrontPass(playerDistance, localLead);
				return true;
			}
			if (role != Role.Host)
			{
				return false;
			}
			foreach (Human human in humans)
			{
				if (human.Seen && human.OnRoad && human.Peer != NoHuman && !passUsed.Contains(human.Peer) &&
					BossBrain.FrontPassWindow(FrontPassLead(human.Distance)) && brain.BeginFrontPass())
				{
					passUsed.Add(human.Peer);
					ramTarget = human.Peer;
					ramSeq = (ramSeq + 1) & 0xFF;
					LogFrontPass(human.Distance, FrontPassLead(human.Distance));
					break;
				}
			}
			return false;
		}

		/// <summary>Steer the truck toward the passing driver.</summary>
		private float RamLane(float localLateral)
		{
			if (!brain.FrontRamActive || ramTarget == NoHuman)
			{
				return 0f;
			}
			if (ramTarget == LocalHuman)
			{
				return FrontPassLead(playerDistance) > 0f ? localLateral : 0f;
			}
			foreach (Human human in humans)
			{
				if (human.Seen && human.Peer == ramTarget)
				{
					return FrontPassLead(human.Distance) > 0f ? human.Lateral : 0f;
				}
			}
			return 0f;
		}

		/// <summary>Apply ice only on the targeted driver's machine while the host advances the rig.</summary>
		private bool ObserveFrontRam(float lead, bool driving)
		{
			if (!haveState)
			{
				return false;
			}
			bool mine = remoteRam.RamActive && remoteRam.RamTarget == Net.LocalId;
			bool newRam = mine && (!sawRamState || ramSeq != remoteRam.RamSeq);
			bool hold = mine && driving && !BossBrain.FrontPassCleared(lead) && (newRam || ramTarget == LocalHuman);
			ramTarget = hold ? LocalHuman : NoHuman;
			if (!mine)
			{
				sawRamState = false;
			}
			else if (hold && newRam)
			{
				sawRamState = true;
				ramSeq = remoteRam.RamSeq;
				Mod.Info($"Workshop front pass: {Clock:0.00}s {brain.CurrentZone} guest accepted ram {ramSeq}, lead {lead:0.0}, age {remoteRam.RamAge:0.00}.");
			}
			return hold && newRam;
		}

		private float FrontPassLead(float driverDistance) => brain.Course.FrontPassLead(brain.Distance, driverDistance);

		private void LogFrontPass(float driverDistance, float lead) =>
			Mod.Info($"Workshop front pass: {Clock:0.00}s {brain.CurrentZone} {brain.Phase} ram {ramSeq}, target {ramTarget}, lead {lead:0.0}, race gap {driverDistance - brain.Distance:0.0}.");

		/// <summary>The host's state with the ram's target and swerve.</summary>
		private BossSnapshot Snapshot()
		{
			BossSnapshot snapshot = brain.Capture(Clock);
			snapshot.RamSeq = ramSeq;
			snapshot.RamActive = brain.FrontRamActive && ramTarget != NoHuman;
			snapshot.RamTarget = ramTarget == LocalHuman ? Net.LocalId : ramTarget;
			snapshot.RamLane = ramLane;
			snapshot.RamAge = brain.FrontRamAge;
			Vector3 hitch = truck.HitchAngles;
			snapshot.HitchPitch = hitch.x;
			snapshot.HitchYaw = hitch.y;
			snapshot.HitchRoll = hitch.z;
			snapshot.Tow = phaseTow;
			snapshot.Gifts = props.Capture();
			snapshot.Wreck = wreck;
			snapshot.TruckIce = finale.CaptureIce();
			return snapshot;
		}

		/// <summary>A tailgater's attack goes to the driver close behind (nearest where the brain saw them), not by threat.</summary>
		private int CloseCandidate(bool localInReach)
		{
			int best = -1, index = 0;
			float bestGap = float.PositiveInfinity;
			if (localInReach)
			{
				best = 0;
				bestGap = Mathf.Abs(playerDistance - brain.CloseTarget);
				index = 1;
			}
			foreach (Human human in humans)
			{
				if (human.Seen && InReach(human.Distance))
				{
					float gap = Mathf.Abs(human.Distance - brain.CloseTarget);
					if (gap < bestGap)
					{
						best = index;
						bestGap = gap;
					}
					index++;
				}
			}
			return best;
		}

		private readonly List<WorkshopAllies.Traffic> nearbyHumans = new List<WorkshopAllies.Traffic>(TestRoute.GridSize);

		/// <summary>The other players' road positions for ally spacing and ammo priority.</summary>
		private List<WorkshopAllies.Traffic> HumansNearby()
		{
			nearbyHumans.Clear();
			foreach (Human human in humans)
			{
				if (human.Seen && human.OnRoad && !human.InPhaseFlight)
				{
					nearbyHumans.Add(new WorkshopAllies.Traffic
					{
						Distance = human.Distance, Lane = human.Lateral, Speed = human.Speed, SideSpeed = human.SideSpeed, OnRoad = true,
					});
				}
			}
			return nearbyHumans;
		}

		/// <summary>The race clock the room shares, or 0 before the start (the stock clock is meaningless until then).</summary>
		private float Clock => manager.raceStarted ? manager.TimeSinceRaceStart : 0f;

		/// <summary>The host's driver is over the line (or out) while another player still drives: the chase runs on for them.</summary>
		private bool localDone;

		/// <summary>The host carried its chase on past its own finish; the fight is settled once the last player is done.</summary>
		private bool carriedOn;

		/// <summary>Is another player still short of the finish? Their stand-ins as last measured (the host's chase measures them every step).</summary>
		private bool OthersRacing()
		{
			foreach (Human human in humans)
			{
				if (human.Seen && human.Distance < path.Finish)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Every player is done: as the solo finish does, a Yeti still standing escapes. Sent once more, reliably, so the followers
		/// still in the scene show the same ending.
		/// </summary>
		private void EndRoomFight()
		{
			carriedOn = false;
			if (brain.Phase != BossBrain.State.Cleared)
			{
				brain.Escape();
			}
			ClearBarrels();
			effects.Clear();
			magic.Clear();
			Mod.Wire?.Send(BossRoom.Write(Snapshot()), Net.Everyone, true);
			Mod.Info($"Workshop room: every player is done; the fight ends {brain.Phase}.");
		}

		/// <summary>The RPG mod's rocket stepping from <paramref name="from"/> to <paramref name="to"/>: does it meet the truck's open rear here?</summary>
		internal static bool RocketMeetsTruck(Vector3 from, Vector3 to, out Vector3 point, out Vector3 normal)
		{
			point = normal = default;
			BossChase chase = current;
			if (chase == null || !chase.active || !chase.truck.gameObject.activeSelf)
			{
				return false;
			}
			if (chase.brain.RoofExposed && chase.truck.RoofCrossing(from, to, out point))
			{
				normal = (from - to).normalized;
				return true;
			}
			if (chase.brain.TruckTarget)
			{
				Vector3 span = to - from;
				return span.sqrMagnitude > 0f && chase.truck.ShotTruck(new Ray(from, span.normalized), span.magnitude, out point, out normal);
			}
			return chase.truck.RearCrossing(from, to, out point, out normal);
		}

		/// <summary>
		/// An RPG rocket went off at <paramref name="at"/>: a Yeti in reach through the open door takes its blast by the RPG's own
		/// <paramref name="falloff"/>, scaled against the shotgun (<see cref="RpgBlasts.Scale"/>) and by the guns' damage scale.
		/// </summary>
		internal static void RocketBlast(Vector3 at, Func<float, float> falloff)
		{
			BossChase chase = current;
			if (chase == null || !chase.active || chase.rescue.PlayerInTow || chase.localDone || !chase.manager.raceStarted ||
				!chase.truck.gameObject.activeSelf || !chase.brain.CanDamage)
			{
				return;
			}
			float distance = chase.brain.TruckTarget ? chase.truck.TruckBlastReach(at)
				: chase.brain.RoofExposed ? chase.truck.RoofBlastReach(at) : chase.truck.BlastReach(at, chase.brain.Door);
			if (distance < 0f)
			{
				return;
			}
			float share = falloff(distance);
			GunUpgrade rpg = PlayerStats.gunUpgrade;
			if (!(share > 0f) || rpg == null)
			{
				return;
			}
			float damage = Stats.Get(Stat.WeaponDamage, rpg.damage) * share * RpgBlasts.Scale(rpg) * ShotDamageScale;
			if (chase.brain.TruckTarget && chase.role == Role.Follower)
			{
				chase.ClaimShot(damage, null, at, Vector3.forward);
			}
			else if (chase.ApplyHit(damage, LocalHuman))
			{
				TextController.EnqueueRandomText(0.5f, "DIRECT HIT");
				Mod.Info($"Workshop RPG: blast {distance:0.0} units from the Yeti ({share:P0}) for {damage:0.0}.");
			}
		}

		// ---- results ---------------------------------------------------------------------------------------------------

		/// <summary>This machine's name in a room (the Steam persona the Multiplayer mod uses, read by name), else "You".</summary>
		private static string LocalName()
		{
			try
			{
				object name = AccessTools.TypeByName("Steamworks.SteamClient")?.GetProperty("Name")?.GetValue(null);
				if (name is string text && text.Length > 0)
				{
					return text;
				}
			}
			catch (Exception e)
			{
				Mod.Info("Workshop results: no Steam name (" + e.Message + ").");
			}
			return "You";
		}

		private RunStats.Row AiRow(EnemyController enemy)
		{
			string name = enemy.skinController?.carName;
			return stats.Get(RunStats.AiKey | (uint)enemy.GetInstanceID(), false, name);
		}

		internal static RunStats CaptureSoloResults()
		{
			BossChase chase = current;
			if (chase == null || !chase.active || chase.role != Role.Solo || chase.resultsRace.HasValue)
			{
				return null;
			}
			chase.TrackResults(flush: true);
			return chase.stats;
		}

		internal static void FlushRoomResults()
		{
			if (current != null && current.active && current.resultsRace.HasValue)
			{
				current.TrackResults(flush: true);
			}
		}

		/// <summary>Read the stock finish record, and publish a final sample before Multiplayer leaves the track scene.</summary>
		private void TrackResults(bool flush = false)
		{
			bool changed = false;
			RunStats.Outcome outcome = brain.Phase switch
			{
				BossBrain.State.Cleared => RunStats.Outcome.Won,
				BossBrain.State.Escaped => RunStats.Outcome.Escaped,
				_ => RunStats.Outcome.Incomplete,
			};
			if (outcome != RunStats.Outcome.Incomplete && stats.Result != outcome)
			{
				stats.Result = outcome;
				changed = true;
			}
			if (resultsRace.HasValue)
			{
				WorkshopResults.ReadRoomRows();
			}
			LapManager laps = manager.lapManager;
			RunStats.Row me = stats.Get(LocalHuman, true);
			CarLink link = manager.playerCarlink;
			bool wrecked = link != null && link.hp <= 0f;
			if (wrecked && !localWrecked && manager.raceStarted && !localFinished)
			{
				me.Respawns++;
			}
			localWrecked = wrecked;
			if (dodgeAt >= 0f && Time.time >= dodgeAt)
			{
				if (link != null && link.hp >= dodgeHp - 0.5f && !rescue.PlayerInTow)
				{
					me.Dodges++;
				}
				dodgeAt = -1f;
			}
			if (!localFinished && manager.raceStarted && laps?.leaderboard != null && laps.PlayerCar != null &&
				laps.leaderboard.TryGetValue(laps.PlayerCar, out var localEntry) && localEntry.isFinished && localEntry.totalTime >= 0f)
			{
				localFinished = true;
				me.Time = localEntry.totalTime;
				changed = true;
				Mod.Info($"Workshop results: over the line at {RunStats.Clock(me.Time)}, {me.Damage:0} damage, {me.Dodges} dodges, {me.Respawns} respawns.");
			}
			if (role != Role.Follower && allies != null && manager.raceStarted)
			{
				if (flush) SplitStandIns();
				foreach (EnemyController enemy in realCars)
				{
					if (enemy == null)
					{
						continue;
					}
					RunStats.Row row = AiRow(enemy);
					if (!enemy.alive && wreckedAi.Add(enemy) && !row.Finished)
					{
						row.Respawns++;
					}
					else if (enemy.alive)
					{
						wreckedAi.Remove(enemy);
					}
					if (!row.Finished && laps?.leaderboard != null && laps.leaderboard.TryGetValue(enemy.gameObject, out var entry) &&
						entry.isFinished && entry.totalTime >= 0f)
					{
						row.Time = entry.totalTime;
						changed = true;
					}
				}
			}
			if (resultsRace is int race && manager.raceStarted && Mod.Wire != null && (flush || changed || Time.unscaledTime >= nextResultSend))
			{
				nextResultSend = Time.unscaledTime + 3f;
				foreach (RunStats.Row row in stats.Rows)
				{
					if (row.Key == LocalHuman || (role == Role.Host && !row.Human))
					{
						Mod.Wire.Send(BossRoom.Result(race, stats.Result, row), Net.Everyone, true);
					}
				}
			}
		}

		private bool InReach(float distance)
		{
			float gap = brain.Distance - distance;
			return gap >= 0f && gap <= 260f;
		}

		private void WarnAttack(AttackCue cue)
		{
			BossBrain.Throw attack = cue.Kind;
			pairedKind = cue.SecondBarrel;
			// For the results: an attack aimed at this machine's driver that leaves the car unhurt is a dodge (an ammo roll is a gift).
			aimedAtMe = (attack != BossBrain.Throw.AmmoRoll || pairedKind is not (BossBrain.Throw.None or BossBrain.Throw.AmmoRoll)) && !rescue.PlayerInTow && !localFinished &&
				(attack is BossBrain.Throw.BrakeCheck or BossBrain.Throw.Cutoff ? cue.TargetPeer == LocalHuman : Mathf.Abs(cue.TargetDistance - playerDistance) < 25f);
			float lateral = cue.TargetLateral, speed = cue.TargetSpeed;
			if (BossBrain.IsBarrel(attack))
			{
				barrel.Warn(attack, cue.TargetDistance, speed, lateral, brain.Distance, brain.Speed);
				if (pairedKind != BossBrain.Throw.None)
				{
					float secondLane = BarrelRules.PairedLane(pairedKind, barrel.Lane, lateral);
					secondBarrel.Warn(pairedKind, cue.TargetDistance, speed, lateral, brain.Distance, brain.Speed, secondLane);
					Mod.Info($"Workshop Village barrel pair: {attack} in lane {barrel.Lane:0.#}, {pairedKind} in lane {secondLane:0.#}.");
				}
				return;
			}

			float side = lateral < 0f ? -1f : 1f;
			cutoffSweep = attack == BossBrain.Throw.Cutoff ? lateral : 0f;
			if (attack == BossBrain.Throw.Ice || attack == BossBrain.Throw.Snow || BossBrain.IsRoofAttack(attack))
			{
				specialLane = Mathf.Clamp(Mathf.Round(lateral / BarrelRules.LaneWidth), -1f, 1f) * BarrelRules.LaneWidth;
				float ahead = attack == BossBrain.Throw.FrostBolt ? RoofMagic.BoltFlight : 0.2f;
				specialTarget = cue.TargetDistance + Mathf.Max(12f, speed * (BossBrain.UnderhandRelease + ahead));
				if (attack == BossBrain.Throw.IceWall)
				{
					specialTarget = cue.WallDistance;
					wallLanes.Clear();
					wallLanes.Add(specialLane);
					if ((cue.Seq & 1) == 0)
					{
						wallLanes.Add(specialLane == 0f ? side * BarrelRules.LaneWidth : 0f);
					}
					barrel.WarnRoof(specialTarget, RoofMagic.BlockWidth, RoofMagic.BlockDepth, wallLanes);
				}
				else if (attack == BossBrain.Throw.FrostBolt)
				{
					boltLane[0] = specialLane;
					barrel.WarnRoof(specialTarget, RoofMagic.BoltWidth, RoofMagic.BoltDepth, boltLane);
				}
				else
				{
					barrel.WarnSlick(specialTarget, specialLane);
				}
			}

			string warning = attack switch
			{
				BossBrain.Throw.Snow => "SNOW CLOUD",
				BossBrain.Throw.Ice => "ICE SLICK",
				BossBrain.Throw.FrostBolt => "FROST BOLT",
				BossBrain.Throw.IceWall => "ICE WALL",
				BossBrain.Throw.BrakeCheck => "BRAKE CHECK",
				BossBrain.Throw.Cutoff => lateral < 0f ? "LEFT SWIPE" : "RIGHT SWIPE",
				_ => "SIDE SWIPE"
			};
			if (attack != BossBrain.Throw.BrakeCheck || aimedAtMe)
			{
				TextController.EnqueueRandomText(0.8f, warning);
			}
		}

		private void ReleaseAttack(BossBrain.Throw attack, float lateral, bool driving)
		{
			if (aimedAtMe && manager.playerCarlink != null)
			{
				aimedAtMe = false;
				dodgeAt = Time.time + 2.5f;
				dodgeHp = manager.playerCarlink.hp;
			}
			if (BossBrain.IsBarrel(attack))
			{
				// In the finale the Yeti in the bay only cracks a leaf open to push a barrel out.
				Vector3 release = truck.ReleasePoint(brain.TwoYeti);
				if (pairedKind != BossBrain.Throw.None)
				{
					// The partner follows on the shared clock, counted from the cue's own release so a late guest launches it in step.
					float releasedAt = Clock - Mathf.Max(0f, brain.AttackTime - BossBrain.ReleaseTime(attack));
					secondLaunchAt = releasedAt + BarrelRules.PairStagger;
					secondLaunchSeq = attackSeq | BossRoom.SecondBarrelBit;
					release -= PairApart();
				}
				barrel.Launch(release, attackSeq);
			}
			else if (attack == BossBrain.Throw.FrostBolt)
			{
				magic.Bolt(truck.RoofGrip, specialTarget, specialLane);
			}
			else if (attack == BossBrain.Throw.IceWall)
			{
				barrel.EndWarning();
				effects.IcePound(truck.RoofDeck);
				magic.Wall(specialTarget, wallLanes);
			}
			else if (attack == BossBrain.Throw.Ice || attack == BossBrain.Throw.Snow)
			{
				barrel.EndWarning();
				var target = path.Sample(specialTarget, specialLane);
				if (attack == BossBrain.Throw.Ice)
				{
					effects.IcePound(truck.IcePound);
					effects.Slick(target.Point, target.Forward);
				}
				else
				{
					bool caught = driving && Mathf.Abs(lateral - specialLane) < 7f && Mathf.Abs(playerDistance - specialTarget) < 30f;
					effects.Snow(target.Point + Vector3.up * 2.5f, caught);
				}
			}
		}

		private readonly List<float> wallLanes = new List<float>(2);
		private readonly float[] boltLane = new float[1];

		/// <summary>Whether this machine's driver is still participating in the fight.</summary>
		private bool vulnerablePlayerNow => !rescue.PlayerInTow && !localDone;

		private void CheckRam(CarControllerNew player)
		{
			ramApproach = player.rb != null ? player.rb.linearVelocity : Vector3.zero;
			if (!CanRam(player))
			{
				return;
			}
			FindRamEquipment(player);
			if (brain.CanRamWheels && ScoreWheelRam(truck.SpikeWheelDamage(player, spike, brain.Speed)))
			{
				return;
			}
			if (brain.BayExposed)
			{
				ScoreRearRam(truck.RearSpikeDamage(player, spike, brain.Speed));
			}
		}

		private void ScoreRearRam(float damage)
		{
			if (ApplyHit(damage * RamDamageScale, LocalHuman))
			{
				nextRam = brain.Elapsed + RamCooldown;
				if (brain.Phase == BossBrain.State.Chasing)
				{
					TextController.EnqueueRandomText(0.5f, "RAM HIT");
				}
			}
		}

		private bool CanRam(CarControllerNew player) => active && isActiveAndEnabled && manager.raceStarted &&
			!RaceTracker.Ended && !GameManager.raceOver && vulnerablePlayerNow &&
			brain.Elapsed >= nextRam && player != null && player.rb != null && !player.rb.isKinematic &&
			manager.playerCarlink != null && manager.playerCarlink.hp > 0f;

		private void FindRamEquipment(CarControllerNew player)
		{
			if (!equipmentFound)
			{
				plow = player.GetComponentInChildren<Ram>();
				plowBlade = plow != null ? plow.GetComponent<Collider>() : null;
				spike = player.GetComponentInChildren<Spike>();
				equipmentFound = true;
			}
		}

		private void OnTruckContact(Collision collision)
		{
			CarControllerNew player = manager.playerCarController;
			if (!brain.CanRamWheels || !CanRam(player) || collision.rigidbody == null)
			{
				return;
			}
			FindRamEquipment(player);
			if (collision.rigidbody != player.rb && (plowBlade == null || collision.rigidbody != plowBlade.attachedRigidbody))
			{
				return;
			}
			if (!ScoreWheelRam(truck.WheelRamDamage(player, collision, ramApproach, plow, plowBlade)) && brain.BayExposed)
			{
				ScoreRearRam(truck.RearPlowDamage(player, collision, plow, plowBlade));
			}
		}

		private bool ScoreWheelRam(float damage)
		{
			if (!ApplyHit(damage, LocalHuman, wheelRam: true))
			{
				return false;
			}
			nextRam = brain.Elapsed + RamCooldown;
			TextController.EnqueueRandomText(0.5f, "WHEEL RAM");
			return true;
		}

		private void GunHit(Gun gun, Vector3 point, Vector3 direction, bool exposed)
		{
			float damage = Mathf.Min(gun.Damage * ShotDamageScale, 200f);
			if (exposed && brain.CanDamage && damage > 0f && role == Role.Follower)
			{
				ClaimShot(damage, gun.bulletHitEffect, point, direction);
				return;
			}

			bool yeti = !brain.TruckTarget;
			bool red = exposed && role != Role.Follower && ApplyHit(gun.Damage * ShotDamageScale, LocalHuman) && yeti;
			SpawnShotPuff(gun.bulletHitEffect, point, direction, red);
		}

		private void ClaimShot(float damage, GameObject prefab, Vector3 point, Vector3 direction)
		{
			Transform frame = truck.HitFrame;
			int id = ++shotId;
			pendingShotPuffs[id & (pendingShotPuffs.Length - 1)] = new ShotPuff
			{
				Id = id, Until = Clock + 1f, Prefab = prefab,
				Point = frame.InverseTransformPoint(point), Direction = frame.InverseTransformDirection(direction),
			};
			Mod.Wire.SendToHost(BossRoom.Shot(id, brain.CurrentZone, brain.Phase, Mathf.Min(damage, 200f)));
		}

		private void ConfirmGunHit(int id, float damage, bool yeti)
		{
			ref ShotPuff pending = ref pendingShotPuffs[id & (pendingShotPuffs.Length - 1)];
			if (pending.Id != id || pending.Until <= 0f)
			{
				return;
			}
			stats.Get(LocalHuman, true).Damage += damage;
			if (Clock <= pending.Until && truck.gameObject.activeSelf)
			{
				Transform frame = truck.HitFrame;
				SpawnShotPuff(pending.Prefab, frame.TransformPoint(pending.Point), frame.TransformDirection(pending.Direction), red: yeti);
			}
			pending = default;
		}

		private static void SpawnShotPuff(GameObject prefab, Vector3 point, Vector3 direction, bool red)
		{
			if (prefab == null)
			{
				return;
			}
			GameObject puff = Object.Instantiate(prefab, point - direction * 0.05f, Quaternion.LookRotation(-direction));
			if (red)
			{
				YetiHitPuff.Tint(puff);
			}
		}

		/// <summary>A hit on the Yeti from <paramref name="who"/> (a human's room id, or <see cref="NoHuman"/> for the AI).</summary>
		private bool ApplyHit(float damage, ulong who, bool wheelRam = false) => ApplyHit(damage, who, out _, wheelRam);

		private bool ApplyHit(float damage, ulong who, out float applied, bool wheelRam = false)
		{
			applied = 0f;
			if (role == Role.Follower)
			{
				// The host decides: its next state carries the health and any gate this hit reached.
				if (!(wheelRam ? brain.CanRamWheels : brain.CanDamage) || !(damage > 0f))
				{
					return false;
				}
				Mod.Wire.SendToHost(wheelRam ? BossRoom.WheelRam(brain.CurrentZone, damage, brain.TruckTarget) : BossRoom.Hit(Mathf.Min(damage, 200f)));
				return true;
			}
			var before = brain.Phase;
			var attackBefore = brain.Attack;
			applied = brain.ApplyDamage(damage, wheelRam);
			if (applied <= 0f)
			{
				return false;
			}
			EndInterruptedRoofWarning(attackBefore);
			if (who != NoHuman)
			{
				threat.Record(who, brain.Elapsed, applied);
			}
			if (who == LocalHuman)
			{
				stats.Get(LocalHuman, true).Damage += applied;
			}
			if (brain.Phase != before)
			{
				if (brain.Phase == BossBrain.State.TruckCrash)
				{
					wreck = truck.CaptureWreck();
				}
				ClearBarrels();
				effects.Clear();
				magic.Clear();
				string message = brain.Phase switch
				{
					BossBrain.State.TruckFight => "TARGET THE TRUCK",
					BossBrain.State.TruckCrash => "TRUCK GOING DOWN",
					_ => "PHASE CLEARED",
				};
				TextController.EnqueueRandomText(1.5f, message);
			}
			return true;
		}

		/// <summary>The cars still driving, for the field size and the first car's place (combat resumes when it reaches a loop).</summary>
		private float SamplePack(float dt)
		{
			pack.Clear();
			SplitStandIns();
			MeasureHumans(dt);
			int registered = 1;
			bool playerDriving = !localDone && !rescue.PlayerInTow && (manager.playerCarlink == null || manager.playerCarlink.hp > 0f);
			if (playerDriving)
			{
				pack.Add(playerDistance);
			}
			foreach (EnemyController enemy in manager.Enemies)
			{
				if (enemy == null)
				{
					continue;
				}
				registered++;
			}
			allies.Sample(realCars, manager.playerCarController, playerDistance, playerDriving, HumansNearby(), pack);
			foreach (Human human in humans)
			{
				if (human.Seen && !human.InPhaseFlight)
				{
					pack.Add(human.Distance);
				}
			}
			registeredCars = Math.Max(registeredCars, registered);
			if (registeredCars > brain.FieldCars)
			{
				brain.SetFieldCars(registeredCars);
				Mod.Info($"Workshop field: {registeredCars} cars, Yeti health scale {brain.HealthScale:0.##}.");
			}
			pack.Sort();
			return BossBrain.PackLeader(pack);
		}

		/// <summary>The Multiplayer mod's stand-ins (other players' cars) apart from this machine's own AI drivers.</summary>
		private void SplitStandIns()
		{
			standIns.Clear();
			realCars.Clear();
			foreach (EnemyController enemy in manager.Enemies)
			{
				if (enemy != null)
				{
					(IsStandIn(enemy) ? standIns : realCars).Add(enemy);
				}
			}
		}

		/// <summary>The other players' places on the road, their speeds taken from how far they moved (a stand-in's body is kinematic).</summary>
		private void MeasureHumans(float dt)
		{
			for (int i = humans.Count - 1; i >= 0; i--)
			{
				if (humans[i].Car == null || !standIns.Contains(humans[i].Car))
				{
					humans.RemoveAt(i);
				}
			}
			foreach (EnemyController car in standIns)
			{
				int index = HumanIndex(car);
				Human human = index >= 0 ? humans[index] : new Human { Car = car, Peer = PeerOf(car) };
				Vector3 position = car.transform.position;
				bool wasInFlight = human.InPhaseFlight;
				int slot = phaseTow.Drivers == null ? -1 : Array.IndexOf(phaseTow.Drivers, human.Peer);
				human.InPhaseFlight = slot >= 0 && (phaseTow.Active(Clock) || wasInFlight && position.y > 5f);
				float hint = wasInFlight && slot >= 0
					? TowRules.TransferSlot(brain.ZoneStart(phaseTow.Destination), slot).Distance
					: human.Seen ? human.Distance : brain.Distance - 60f;
				if (remoteCatchups.TryGetValue(human.Peer, out var catchup))
				{
					if (Clock >= catchup.Expires)
					{
						remoteCatchups.Remove(human.Peer);
					}
					else if (catchup.Distance >= 0f && (path.Sample(catchup.Distance).Point - position).sqrMagnitude < 120f * 120f)
					{
						hint = catchup.Distance;
						remoteCatchups.Remove(human.Peer);
						if (car.carController != null)
						{
							Track.RouteFor(manager.lapManager)?.Relocated(car.carController.gameObject, hint);
						}
					}
				}
				float distance = human.InPhaseFlight ? hint : path.Project(position, hint);
				if (wasInFlight && !human.InPhaseFlight && car.carController != null)
				{
					Track.RouteFor(manager.lapManager)?.Relocated(car.carController.gameObject, distance);
				}
				float speed = human.Seen && !wasInFlight && dt > 0f ? (distance - human.Distance) / dt : 0f;
				human.WorldVelocity = human.Seen && !wasInFlight && dt > 0f
					? Vector3.Lerp(human.WorldVelocity, (position - human.Position) / dt, 0.25f) : Vector3.zero;
				human.Position = position;
				var axis = path.Sample(distance);
				float lateral = Vector3.Dot(position - axis.Point, Vector3.Cross(Vector3.up, axis.Forward));
				human.SideSpeed = human.Seen && !wasInFlight && dt > 0f ? Mathf.Lerp(human.SideSpeed, (lateral - human.Lateral) / dt, 0.25f) : 0f;
				human.Speed = human.Seen ? Mathf.Lerp(human.Speed, speed, 0.25f) : speed;
				human.Distance = distance;
				human.Lateral = lateral;
				human.Seen = car.alive && !remoteCatchups.ContainsKey(human.Peer);
				human.OnRoad = !human.InPhaseFlight && Mathf.Abs(human.Lateral) <= TestRoute.HalfWidth && Mathf.Abs(position.y - axis.Point.y) < 4.5f;
				if (index >= 0)
				{
					humans[index] = human;
				}
				else
				{
					humans.Add(human);
				}
			}
		}

		private int HumanIndex(EnemyController car)
		{
			for (int i = 0; i < humans.Count; i++)
			{
				if (humans[i].Car == car)
				{
					return i;
				}
			}
			return -1;
		}

		/// <summary>
		/// The human the truck paces and picks its attack gap from: the furthest along the road, so the truck stays passable for
		/// the leader. This machine's own driver while the truck is busy ramming them.
		/// </summary>
		private (float Distance, float Speed) Focus(float localDistance, float localSpeed)
		{
			float distance = localDistance, speed = localSpeed;
			if (brain.FrontRamActive && ramTarget != NoHuman)
			{
				if (ramTarget == LocalHuman)
				{
					return (brain.Distance + FrontPassLead(distance), speed);
				}
				foreach (Human human in humans)
				{
					if (human.Seen && human.Peer == ramTarget)
					{
						return (brain.Distance + FrontPassLead(human.Distance), human.Speed);
					}
				}
			}
			bool localOut = localDone || rescue.PlayerInTow || (manager.playerCarlink != null && manager.playerCarlink.hp <= 0f);
			foreach (Human human in humans)
			{
				if (human.Seen && (localOut || human.Distance > distance))
				{
					distance = human.Distance;
					speed = human.Speed;
					localOut = false;
				}
			}
			return (distance, speed);
		}

		private void LogCombatPace(float distance)
		{
			if (brain.CombatTargetSpeed is not float target)
			{
				nextPaceLog = 0f;
				return;
			}
			if (Mod.Verbose?.Value != true || brain.Elapsed < nextPaceLog)
			{
				return;
			}
			nextPaceLog = brain.Elapsed + 2f;
			string location = FormattableString.Invariant($"t={brain.Elapsed:0.0}s zone={brain.CurrentZone} phase={brain.Phase} distance={distance:0.0}");
			string speeds = FormattableString.Invariant($"cruise={brain.CruiseSpeed:0.0} road={brain.CombatRoadSpeed:0.0} target={target:0.0} actual={brain.Speed:0.0}");
			Mod.Info($"Workshop combat pace: {location} {speeds} units/s.");
		}

		// ---- the room ---------------------------------------------------------------------------------------------

		private void SendHello()
		{
			nextHello = Time.realtimeSinceStartup + 2f;
			Mod.Wire?.SendToHost(BossRoom.Hello());
			Mod.Info("Workshop room: asked the host for the chase.");
		}

		private double nextBarrel;

		/// <summary>The barrel's body, from whichever machine holds it, 15 times a second and unreliably (the playback covers a lost one).</summary>
		private void SendBarrels()
		{
			if (role == Role.Solo || Time.realtimeSinceStartupAsDouble < nextBarrel) return;
			nextBarrel = Time.realtimeSinceStartupAsDouble + BossRoom.BarrelInterval;
			foreach (ChaseBarrel thrown in barrels)
			{
				if (thrown.Holding && thrown.BodyState(out BodyState state))
				{
					Mod.Wire.Send(BossRoom.Write(thrown.Seq, state), Net.Everyone, false);
				}
			}
		}

		private Vector3 PairApart() => truck.HitFrame.right * (3.1f * Mathf.Sign(secondBarrel.Lane - barrel.Lane));

		/// <summary>Throw the paired barrel once its staggered time comes; drop it if the fight stops first.</summary>
		private void LaunchSecondBarrel()
		{
			if (secondLaunchAt < 0f)
			{
				return;
			}
			if (!brain.Fighting)
			{
				secondLaunchAt = -1f;
				secondBarrel.Clear();
				return;
			}
			if (Clock >= secondLaunchAt)
			{
				secondLaunchAt = -1f;
				secondBarrel.Launch(truck.ReleasePoint(brain.TwoYeti) + PairApart(), secondLaunchSeq);
			}
		}

		private ChaseBarrel BarrelFor(int sequence) => (sequence & BossRoom.SecondBarrelBit) == 0 ? barrel : secondBarrel;

		private void ClearBarrels()
		{
			foreach (ChaseBarrel thrown in barrels) thrown.Clear();
			pairedKind = BossBrain.Throw.None;
			secondLaunchAt = -1f;
		}

		/// <summary>
		/// This machine's cars (its driver; on the host its AI too) about to touch the barrel another machine holds take its body a moment
		/// before (Open World's contact physics): the host settles at once, a follower takes it here and claims it from the host.
		/// </summary>
		private void TakeBarrelIfTouching(ChaseBarrel thrown)
		{
			if (role == Role.Solo || thrown.Holding)
			{
				return;
			}
			bool touching = thrown.AboutToTouch(manager.playerCarController);
			if (!touching && role == Role.Host)
			{
				foreach (EnemyController enemy in manager.Enemies)
				{
					if (enemy != null && enemy.alive && !IsStandIn(enemy) && thrown.AboutToTouch(enemy.carController))
					{
						touching = true;
						break;
					}
				}
			}
			if (!touching)
			{
				return;
			}
			int seq = thrown.Seq, take = thrown.Takes;
			if (role == Role.Host)
			{
				if (thrown.SettleTake(seq, take, Net.LocalId))
				{
					Mod.Wire.Send(BossRoom.Holder(seq, thrown.Takes, Net.LocalId));
				}
			}
			else
			{
				thrown.TakeHere();
				Mod.Wire.SendToHost(BossRoom.Take(seq, take));
			}
			Mod.Info($"Workshop room: took the barrel's body here (take {take}).");
		}

		/// <summary>Send more often during the fast sprint, and reliably when the phase, zone, road or field changes.</summary>
		private void SendState()
		{
			if (role != Role.Host)
			{
				return;
			}
			int forks = brain.Course.Decisions.Count;
			bool ramOn = brain.FrontRamActive && ramTarget != NoHuman;
			bool coverCast = brain.FormingRoofCover;
			bool changed = sentPhase != brain.Phase || sentZone != brain.CurrentZone || sentForks != forks || sentField != brain.FieldCars ||
				sentRamSeq != ramSeq || sentRamOn != ramOn || sentCoverCast != coverCast ||
				sentTow != phaseTow.Destination || sentTowRelease != phaseTow.Release;
			changed |= props.TakeChanged();
			sentRamSeq = ramSeq;
			sentRamOn = ramOn;
			if (!changed && Time.time < nextState)
			{
				return;
			}
			nextState = Time.time + (brain.Phase == BossBrain.State.Sprinting ? BossRoom.SprintStateInterval : BossRoom.StateInterval);
			sentPhase = brain.Phase;
			sentZone = brain.CurrentZone;
			sentForks = forks;
			sentField = brain.FieldCars;
			sentCoverCast = coverCast;
			sentTow = phaseTow.Destination;
			sentTowRelease = phaseTow.Release;
			Mod.Wire.Send(BossRoom.Write(Snapshot()), Net.Everyone, changed);
		}

		/// <summary>
		/// This machine's driver across the road at <see cref="playerDistance"/>, and whether they are driving on it: what
		/// <see cref="Drive"/> works out each step, for an attack released from a room message between steps.
		/// </summary>
		private bool LocalLane(out float lateral)
		{
			CarControllerNew player = manager.playerCarController;
			CarLink link = manager.playerCarlink;
			var axis = path.Sample(playerDistance);
			Vector3 position = player.transform.position;
			lateral = Vector3.Dot(position - axis.Point, Vector3.Cross(Vector3.up, axis.Forward));
			return vulnerablePlayerNow && link != null && link.hp > 0f && player.rb != null && !player.rb.isKinematic &&
				Mathf.Abs(lateral) <= TestRoute.HalfWidth && Mathf.Abs(position.y - axis.Point.y) < 4.5f;
		}

		private void ReadRoom()
		{
			List<(ulong From, byte[] Data)> list = role == Role.Solo ? null : BossRoom.Take();
			if (list == null)
			{
				return;
			}
			foreach ((ulong from, byte[] data) in list)
			{
				// Each message on its own: one that fails is logged and skipped, and the rest of the batch still arrives.
				try
				{
					ReadMessage(from, data);
				}
				catch (Exception e)
				{
					if (!roomWarned)
					{
						roomWarned = true;
						Mod.Log.LogWarning($"Santa's Workshop could not read a room message ({BossRoom.Kind(data)}): {e}");
					}
				}
			}
		}

		private void ReadMessage(ulong from, byte[] data)
		{
			switch (BossRoom.Kind(data))
			{
				case BossRoom.Msg.Hello when role == Role.Host:
					Mod.Wire.Send(BossRoom.Write(Snapshot()), from);
					Mod.Info($"Workshop room: sent the chase to {from}.");
					break;
				case BossRoom.Msg.State when role == Role.Follower && from == Net.HostId && BossRoom.Read(data, out BossSnapshot snapshot):
					TakeState(snapshot);
					break;
				case BossRoom.Msg.Attack when role == Role.Follower && from == Net.HostId && BossRoom.Read(data, out AttackCue cue):
					if (cue.Seq != attackSeq && cue.Truck == brain.TruckTarget && brain.BeginAttack(cue.Kind, Clock - cue.Start))
					{
						attackSeq = cue.Seq;
						WarnAttack(cue);
						// A cue that arrives after its release point lands now, whatever its kind: FollowTick only releases an
						// attack whose release it steps across, so a late snow cloud, slick, frost bolt or ice wall would warn and
						// never land. (A brake-check or cutoff release only closes the dodge count here.)
						if (brain.AttackTime >= BossBrain.ReleaseTime(cue.Kind))
						{
							bool driving = LocalLane(out float lateral);
							ReleaseAttack(cue.Kind, lateral, driving);
						}
					}
					break;
				case BossRoom.Msg.Barrel when BossRoom.Read(data, out int barrelSeq, out BodyState body):
					ChaseBarrel currentBarrel = BarrelFor(barrelSeq);
					if (barrelSeq == currentBarrel.Seq) currentBarrel.TakeState(from, body);
					break;
				case BossRoom.Msg.Take when role == Role.Host && BossRoom.ReadTake(data, out int takeSeq, out int take):
					// First come: the winner goes to everybody; a claim that came second gets the holder back, so it lets go.
					ChaseBarrel requestedBarrel = BarrelFor(takeSeq);
					if (requestedBarrel.SettleTake(takeSeq, take, from))
					{
						Mod.Wire.Send(BossRoom.Holder(takeSeq, requestedBarrel.Takes, from));
					}
					else if (takeSeq == requestedBarrel.Seq)
					{
						Mod.Wire.Send(BossRoom.Holder(takeSeq, requestedBarrel.Takes, requestedBarrel.Holder), from);
					}
					break;
				case BossRoom.Msg.Holder when role == Role.Follower && from == Net.HostId && BossRoom.ReadHolder(data, out int holdSeq, out int holdTake, out ulong holder):
					BarrelFor(holdSeq).SetHolder(holdSeq, holdTake, holder);
					break;
				case BossRoom.Msg.Hit when BossRoom.ReadHit(data, out float damage):
					if (role == Role.Host && !brain.TruckTarget && ApplyHit(damage, from, out float appliedBlast))
					{
						Mod.Wire.Send(BossRoom.Hit(appliedBlast), from, true);
					}
					else if (role == Role.Follower && from == Net.HostId)
					{
						stats.Get(LocalHuman, true).Damage += damage;
					}
					break;
				case BossRoom.Msg.Shot when BossRoom.ReadShot(data, out int id, out var shotZone, out var shotPhase, out float shotDamage):
					if (role == Role.Host && shotZone == brain.CurrentZone && shotPhase == brain.Phase && peerShots.Add((from, id)))
					{
						if (ApplyHit(shotDamage, from, out float appliedShot))
						{
							Mod.Wire.Send(BossRoom.Shot(id, shotZone, shotPhase, appliedShot), from);
						}
					}
					else if (role == Role.Follower && from == Net.HostId)
					{
						ConfirmGunHit(id, shotDamage, shotPhase != BossBrain.State.TruckFight);
					}
					break;
				case BossRoom.Msg.Resupply when BossRoom.ReadResupply(data, out int gift):
					ReceiveResupply(gift, from, data);
					break;
				case BossRoom.Msg.Catchup when from != Net.LocalId && manager.raceStarted && BossRoom.ReadCatchup(data, out float arrival):
					if (arrival == BossRoom.CatchupStarted || arrival <= path.Course.End)
					{
						remoteCatchups[from] = (arrival, Clock + (arrival == BossRoom.CatchupStarted ? 60f : 2f));
					}
					break;
				case BossRoom.Msg.WheelRam when BossRoom.ReadWheelRam(data, out var ramZone, out float wheelDamage, out bool ramTruck):
					if (role == Role.Host && ramZone == brain.CurrentZone && ramTruck == brain.TruckTarget &&
						(!peerWheelRams.TryGetValue(from, out float ready) || brain.Elapsed >= ready) &&
						ApplyHit(wheelDamage, from, out float appliedRam, wheelRam: true))
					{
						peerWheelRams[from] = brain.Elapsed + 0.6f;
						Mod.Wire.Send(BossRoom.WheelRam(ramZone, appliedRam, ramTruck), from, true);
					}
					else if (role == Role.Follower && from == Net.HostId)
					{
						stats.Get(LocalHuman, true).Damage += wheelDamage;
					}
					break;
				case BossRoom.Msg.Prop when role == Role.Host && manager.raceStarted && BossRoom.ReadProp(data, out int prop):
					props.Break(prop, Clock);
					break;
				case BossRoom.Msg.Burst when BossRoom.ReadBurst(data, out int burstSeq, out int burstTake, out var burstKind, out float bx, out float by, out float bz):
					Vector3 burstAt = new Vector3(bx, by, bz);
					if (role == Role.Host)
					{
						BarrelFor(burstSeq).SettleBurst(burstSeq, burstTake, from, burstKind, burstAt);
					}
					else if (from == Net.HostId)
					{
						BarrelFor(burstSeq).BurstHere(burstSeq, burstKind, burstAt);
					}
					break;
				case BossRoom.Msg.Ammo when BossRoom.ReadAmmo(data, out int seq, out ulong winner):
					if (role == Role.Host)
					{
						// First claim wins. A late one finds the barrel gone and gets no answer of its own: the winner's message clears it.
						if (BarrelFor(seq).ClearAmmo(seq))
						{
							Mod.Info($"Ammo barrel {seq} goes to peer {from}.");
							Mod.Wire.Send(BossRoom.Ammo(seq, from));
						}
					}
					else if (role == Role.Follower && from == Net.HostId)
					{
						BarrelFor(seq).ReceiveAmmoClaim(seq, winner == Net.LocalId, manager.playerCarlink);
					}
					break;
			}
		}

		private void TakeState(BossSnapshot snapshot)
		{
			float now = manager.raceStarted ? Clock : snapshot.Clock;
			if (snapshot.Clock < stateClock)
			{
				return; // an older unreliable state that came late
			}
			stateClock = snapshot.Clock;
			remoteRam = snapshot;
			BossBrain.State before = brain.Phase;
			var attackBefore = brain.Attack;
			brain.Follow(snapshot, now - snapshot.Clock);
			EndInterruptedRoofWarning(attackBefore);
			wreck = snapshot.Wreck;
			if (snapshot.Phase == BossBrain.State.Cleared)
			{
				truck.PoseWreck(wreck, BossBrain.CrashDuration, new Vector3(snapshot.HitchPitch, snapshot.HitchYaw, snapshot.HitchRoll));
			}
			phaseTow = snapshot.Tow;
			props.Follow(snapshot.Gifts);
			finale.FollowIce(snapshot.TruckIce);
			if (!haveState)
			{
				haveState = true;
				Mod.Info($"Workshop room: following the host's chase ({brain.CurrentZone}/{brain.Phase}, {brain.Health:0}%).");
			}
			if (before != brain.Phase && (before is BossBrain.State.Chasing or BossBrain.State.TruckFight or BossBrain.State.TruckCrash))
			{
				ClearBarrels();
				effects.Clear();
				magic.Clear();
				string message = brain.Phase switch
				{
					BossBrain.State.Cleared => "CHASE CLEARED",
					BossBrain.State.Escaped => "YETI ESCAPED",
					BossBrain.State.TruckFight => "TARGET THE TRUCK",
					BossBrain.State.TruckCrash => "TRUCK GOING DOWN",
					_ => "PHASE CLEARED",
				};
				TextController.EnqueueRandomText(1.5f, message);
			}
		}

		/// <summary>The host starts the spill and publishes it with the race state.</summary>
		private void BreakProp(int prop)
		{
			if (role == Role.Follower)
			{
				Mod.Wire.SendToHost(BossRoom.Prop(prop));
			}
			else
			{
				props.Break(prop, Clock);
			}
		}

		/// <summary>The holder reports a trigger to the host, which confirms the one burst shown by the whole room.</summary>
		private void SendBurst(ChaseBarrel thrown, BossRoom.BurstKind kind, Vector3 at)
		{
			byte[] data = BossRoom.Burst(thrown.Seq, thrown.Takes, kind, at.x, at.y, at.z);
			if (role == Role.Host)
			{
				Mod.Wire.Send(data, Net.Everyone, true);
			}
			else if (role == Role.Follower)
			{
				Mod.Wire.SendToHost(data, true);
			}
		}

		private void EndInterruptedRoofWarning(BossBrain.Throw before)
		{
			if (BossBrain.IsRoofAttack(before) && brain.FormingRoofCover && brain.Attack == BossBrain.Throw.None && !magic.BoltInFlight)
			{
				barrel.EndWarning();
			}
		}

		private readonly Dictionary<Component, Vector3> ammoBlastTargets = new Dictionary<Component, Vector3>(TestRoute.GridSize);

		/// <summary>The host confirms the center. Each machine damages the cars it drives using the nearest hitbox, as AreaBlast does.</summary>
		private void ApplyAmmoBlast(Vector3 center) => ApplyBlast(center, BarrelRules.AmmoBlastRadius, 18f * BossBrain.AttackDamageScale, 4f);

		/// <summary>The explosive barrel's blast, with the damage the host's stock AreaBlast used to give.</summary>
		private void ApplyExplosiveBlast(Vector3 center) => ApplyBlast(center, BarrelRules.RedBlastRadius, 26f * BossBrain.AttackDamageScale, 4f);

		/// <summary>
		/// Damage the cars this machine drives (its player, and the real AI on the host or alone) as the game's AreaBlast does: the
		/// nearest hitbox, damage falling off linearly to the edge. Stand-ins are left to their own machines.
		/// </summary>
		private void ApplyBlast(Vector3 center, float radius, float damageMax, float damageMin)
		{
			CarControllerNew player = manager.playerCarController;
			CarLink link = manager.playerCarlink;
			bool hitPlayer = vulnerablePlayerNow && link != null && link.hp > 0f && player != null &&
				player.rb != null && !player.rb.isKinematic;
			ammoBlastTargets.Clear();
			foreach (Collider collider in Physics.OverlapSphere(center, radius, LayerMask.GetMask("Player", "Enemy"), QueryTriggerInteraction.Ignore))
			{
				Component target;
				if (hitPlayer && (collider.attachedRigidbody == player.rb || collider.GetComponentInParent<CarControllerNew>() == player))
				{
					target = link;
				}
				else
				{
					EnemyController enemy = collider.GetComponentInParent<EnemyController>();
					if (role == Role.Follower || enemy == null || !enemy.alive || !realCars.Contains(enemy) ||
						collider.attachedRigidbody == null || collider.attachedRigidbody.isKinematic)
					{
						continue;
					}
					target = enemy;
				}
				Vector3 point = collider.ClosestPoint(center);
				if (!ammoBlastTargets.TryGetValue(target, out Vector3 previous) || (point - center).sqrMagnitude < (previous - center).sqrMagnitude)
				{
					ammoBlastTargets[target] = point;
				}
			}

			foreach (var target in ammoBlastTargets)
			{
				Vector3 offset = target.Value - center;
				float damage = Mathf.Lerp(damageMax, damageMin, Mathf.Clamp01(offset.magnitude / radius));
				if (target.Key == link)
				{
					link.TakeCrashDamage(damage, shake: true, DamageKind.Crash);
				}
				else
				{
					Vector3 normal = offset.sqrMagnitude > 0.0001f ? offset.normalized : Vector3.up;
					((EnemyController)target.Key).TakeDamage(damage, target.Value, normal, DamageMarkKind.Impact, byPlayer: false);
				}
			}
			ammoBlastTargets.Clear();
		}

		/// <summary>
		/// This machine's driver (or, on the host, an AI teammate) took the ammo barrel. A guest's take is only a claim until the host
		/// answers; the host's take goes to every machine with the host as the winner.
		/// </summary>
		private void AmmoTaken(int sequence)
		{
			if (role == Role.Follower)
			{
				Mod.Wire.SendToHost(BossRoom.Ammo(sequence, 0UL));
			}
			else if (role == Role.Host)
			{
				Mod.Wire.Send(BossRoom.Ammo(sequence, Net.LocalId));
			}
		}

		private static readonly List<(EnemyController Car, bool StandIn)> standInCache = new List<(EnemyController, bool)>();

		/// <summary>Another player's car in a room: the Multiplayer mod's kinematic stand-in (its class is internal, so found by name).</summary>
		internal static bool IsStandIn(EnemyController enemy)
		{
			for (int i = standInCache.Count - 1; i >= 0; i--)
			{
				if (standInCache[i].Car == null)
				{
					standInCache.RemoveAt(i);
				}
				else if (standInCache[i].Car == enemy)
				{
					return standInCache[i].StandIn;
				}
			}
			bool standIn = Net.InRoom && enemy.GetComponent("RemoteCar") != null;
			standInCache.Add((enemy, standIn));
			return standIn;
		}

		private string Board(TextMeshPro display)
		{
			int health = Mathf.CeilToInt(brain.Health);
			if (shownHealth == health && shownPhase == brain.Phase && shownZone == brain.CurrentZone)
			{
				return boardText;
			}
			shownHealth = health;
			shownPhase = brain.Phase;
			shownZone = brain.CurrentZone;
			string zone = brain.CurrentZone switch
			{
				BossBrain.Zone.NorthPole => "NORTH POLE",
				BossBrain.Zone.Village => "VILLAGE STREETS",
				BossBrain.Zone.Workshop => "TOY WORKS ROAD",
				BossBrain.Zone.Finale => "FROZEN LAKE",
				BossBrain.Zone.ArcticExit => "ARCTIC EXIT",
				_ => "ARCTIC GLACIER"
			};
			string status = brain.Phase switch
			{
				BossBrain.State.Sprinting or BossBrain.State.Regrouping => "REINDEER TOW",
				BossBrain.State.Workshop => "WORKSHOP DRIVE",
				BossBrain.State.TruckFight => "TRUCK " + health + "%",
				BossBrain.State.TruckCrash => "TRUCK GOING DOWN",
				BossBrain.State.Cleared => "CHASE CLEARED",
				BossBrain.State.Escaped => "YETI ESCAPED",
				_ => "YETI " + health + "%"
			};

			healthBar.Clear();
			int blocks = (health + 4) / 5;
			for (int block = 1; block <= 20; block++)
			{
				if (!brain.RoofDefeated && BossBrain.IsHealthGate((block - 1) * 5))
				{
					healthBar.Append("<color=#F5BE63>:</color>");
				}
				healthBar.Append(block <= blocks ? "<color=#B3EAF7>|</color>" : "<color=#536773>|</color>");
			}
			// StatusInfo normally fits the text to the stock leaderboard width. Our prefix replaces its Update.
			float width = BoardLineWidth(display, "8. NNNNNNNNNNNN");
			return boardText = FitBoardLine(display, zone, width) + "\n" + FitBoardLine(display, status, width) + "\n" +
				FitBoardLine(display, healthBar.ToString(), width);
		}

		private static float BoardLineWidth(TextMeshPro display, string line)
		{
			Vector4 margin = display.margin;
			return display.GetPreferredValues(line).x - Mathf.Max(0f, margin.x) - Mathf.Max(0f, margin.z);
		}

		private static string FitBoardLine(TextMeshPro display, string line, float width)
		{
			float measured = BoardLineWidth(display, line);
			return width > 0f && measured > width ? $"<size={Mathf.FloorToInt(100f * width / measured)}%>{line}</size>" : line;
		}

		private void OnDisable()
		{
			if (current == this)
			{
				current = null;
			}
		}

		private void SetReleasedDistance(CarControllerNew car, EnemyController ally, float distance)
		{
			if (ally == null)
			{
				SetPlayerDistance(distance);
				if (localCatchup)
				{
					localCatchup = false;
					SendCatchup(distance);
				}
				return;
			}
			allies?.Relocated(ally, distance);
			Track.RouteFor(manager.lapManager)?.Relocated(car.gameObject, distance);
		}

		private void SendCatchup(float distance)
		{
			if (role != Role.Solo)
			{
				Mod.Wire.Send(BossRoom.Catchup(distance), Net.Everyone, true);
			}
		}

		private bool RemoteCatchup(EnemyController car) => remoteCatchups.TryGetValue(PeerOf(car), out var catchup) &&
			catchup.Distance == BossRoom.CatchupStarted && Clock < catchup.Expires;

		private void SetPlayerDistance(float distance)
		{
			playerDistance = distance;
			var route = Track.RouteFor(manager.lapManager);
			route?.Relocated(manager.playerCarController.gameObject, distance);
		}

		[HarmonyPatch(typeof(PlayerResetLogic), nameof(PlayerResetLogic.ResetOnTrack))]
		private static class ResetRoute
		{
			private const int ResetIndex = 40, SampleCount = 42;
			private static PathManager activePath;
			private static Bounds carBounds;

			private static bool Prefix(PlayerResetLogic __instance, CarControllerNew ___player, PathManager ___path,
				out (List<Vector3> Samples, float RayHeight) __state)
			{
				__state = default;
				BossChase chase = current;
				if (!Running || ___player != chase.manager.playerCarController)
				{
					return true;
				}
				if (chase.rescue.PlayerInTow)
				{
					return false;
				}
				if (___path == null || ___path.sampledPoints == null)
				{
					return true;
				}

				// Give the stock reset its normal obstacle checks, with the actual driven lap as its scan line.
				float first = chase.path.Course.Start;
				float last = chase.path.Course.End - 12f;
				float distance = Mathf.Clamp(chase.path.Project(___player.transform.position, chase.playerDistance), first + 12f, last);
				carBounds = ResetFootprint(___player);
				if (BlockedAt(distance))
				{
					// Stock Reset falls back to its initial sample after 20 failed probes. Make that sample safe too.
					bool found = false;
					for (float offset = 8f; offset <= 192f; offset += 8f)
					{
						float behind = distance - offset, ahead = distance + offset;
						if (behind >= first + 12f && !BlockedAt(behind))
						{
							distance = behind;
							found = true;
							break;
						}
						if (ahead <= last && !BlockedAt(ahead))
						{
							distance = ahead;
							found = true;
							break;
						}
					}
					if (!found)
					{
						TextController.EnqueueRandomText(1f, "RESET BLOCKED");
						return false;
					}
				}
				float spacing = Mathf.Min(6f, (distance - first) / ResetIndex);
				var samples = new List<Vector3>(SampleCount);
				for (int i = 0; i < SampleCount; i++)
				{
					samples.Add(chase.path.Sample(distance + (i - ResetIndex) * spacing).Point);
				}
				__state = (___path.sampledPoints, __instance.rayHeight);
				___path.sampledPoints = samples;
				// The running surface is flat. Start the probe below the Workshop roof.
				__instance.rayHeight = 8f;
				activePath = ___path;
				return true;

				bool BlockedAt(float at)
				{
					var sample = chase.path.Sample(at);
					return TruckBlocks(sample.Point, Quaternion.LookRotation(sample.Forward));
				}
			}

			private static Bounds ResetFootprint(CarControllerNew player)
			{
				Transform root = player.transform;
				Quaternion inverse = Quaternion.Inverse(root.rotation);
				var footprint = new Bounds(Vector3.up, new Vector3(6.2f, 4f, 15.6f));
				foreach (Collider collider in player.GetComponentsInChildren<Collider>())
				{
					if (!collider.enabled || collider.isTrigger || collider.attachedRigidbody != player.rb) continue;
					Bounds bounds = collider is BoxCollider box ? new Bounds(box.center, box.size) : collider.bounds;
					for (int corner = 0; corner < 8; corner++)
					{
						var sign = new Vector3((corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f,
							(corner & 4) == 0 ? -1f : 1f);
						Vector3 point = bounds.center + Vector3.Scale(bounds.extents, sign);
						if (collider is BoxCollider) point = collider.transform.TransformPoint(point);
						footprint.Encapsulate(inverse * (point - root.position));
					}
				}
				return footprint;
			}

			private static bool TruckBlocks(Vector3 at, Quaternion heading)
			{
				Vector3 half = carBounds.extents;
				return current.truck.BlocksReset(new TowClearance.Box(at + heading * carBounds.center,
					heading * Vector3.right * half.x, Vector3.up * half.y, heading * Vector3.forward * half.z));
			}

			private static void Finalizer(PlayerResetLogic __instance, CarControllerNew ___player, PathManager ___path,
				(List<Vector3> Samples, float RayHeight) __state, Exception __exception)
			{
				if (__state.Samples == null)
				{
					return;
				}
				activePath = null;
				___path.sampledPoints = __state.Samples;
				__instance.rayHeight = __state.RayHeight;
				if (__exception == null && Running)
				{
					current.SetPlayerDistance(current.path.Project(___player.transform.position, current.playerDistance));
					current.guidance.PointDriver(___player.transform, current.playerDistance, 0f);
				}
			}

			[HarmonyPatch(typeof(ResetZone), nameof(ResetZone.ClosestIndex))]
			private static class PickRouteSample
			{
				private static bool Prefix(PathManager path, ref int __result)
				{
					if (activePath == null || path != activePath)
					{
						return true;
					}
					__result = ResetIndex;
					return false;
				}
			}

			[HarmonyPatch(typeof(PlayerResetLogic), "CarInTheWay")]
			private static class CheckTruckAtCandidate
			{
				private static void Postfix(Vector3 __0, Quaternion __1, ref bool __result)
				{
					if (!__result && activePath != null && Running)
					{
						__result = TruckBlocks(__0, __1);
					}
				}
			}
		}

		// The gun hook follows OpenWorld/src/Patches.cs, DeerShotPatch, at
		// 008ce305da0c8991e85a5bee0bd0cc6b51bfc48e.
		[HarmonyPatch(typeof(Gun), "FireRay")]
		private static class RearShots
		{
			private const float StockReach = 1000f;

			// Half Grip 0.419 first raycasts, then checks lag-compensated car and tyre hits
			// up to the returned distance. Keep that order for all hits handled by the game.
			private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
			{
				var original = AccessTools.Method(typeof(Physics), nameof(Physics.Raycast),
					new[] { typeof(Ray), typeof(RaycastHit).MakeByRefType(), typeof(float), typeof(int) });
				var replacement = AccessTools.Method(typeof(RearShots), nameof(StockRaycast));
				foreach (CodeInstruction instruction in instructions)
				{
					if (instruction.Calls(original))
					{
						yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
						instruction.operand = replacement;
					}
					yield return instruction;
				}
			}

			private static bool StockRaycast(Ray ray, out RaycastHit hit, float reach, int layers, Gun gun)
			{
				if (!Physics.Raycast(ray, out hit, reach, layers))
				{
					return false;
				}
				BossChase chase = current;
				if (!Active(gun, chase) || !chase.truck.gameObject.activeSelf || chase.brain.TruckTarget ||
					!chase.truck.IsTrailerProxy(hit.collider) || !chase.truck.UsesRearGeometry(ray))
				{
					return true;
				}
				hit = default;
				foreach (RaycastHit candidate in Physics.RaycastAll(ray, reach, layers))
				{
					if (candidate.distance <= reach && !chase.truck.IsTrailerProxy(candidate.collider))
					{
						reach = candidate.distance;
						hit = candidate;
					}
				}
				return hit.collider != null;
			}

			private static bool Active(Gun gun, BossChase chase) => !IsRocket(gun) && chase != null && !chase.rescue.PlayerInTow &&
				chase.manager.raceStarted && !RaceTracker.Ended && !GameManager.raceOver;

			private static bool Prefix(Gun __instance, Vector3 origin, Vector3 direction, ref Vector3 __result)
			{
				BossChase chase = current;
				if (!Active(__instance, chase))
				{
					return true;
				}

				Ray ray = new Ray(origin, direction.normalized);
				ChaseBarrel ammo = null;
				float reach = float.PositiveInfinity;
				foreach (ChaseBarrel thrown in chase.barrels)
				{
					if (thrown.AimAtAmmo(ray, out float hitAmmo) && hitAmmo < reach)
					{
						ammo = thrown;
						reach = hitAmmo;
					}
				}
				if (ammo == null) reach = StockReach;
				int prop = chase.props.Aim(ray, ref reach);
				bool truckHit = false, exposed = false;
				Vector3 point = default;
				if (chase.truck.gameObject.activeSelf && !chase.brain.TruckTarget)
				{
					truckHit = chase.truck.Shot(ray, reach, chase.brain.BayExposed, out point, out exposed);
					if (truckHit)
					{
						reach = Vector3.Distance(origin, point);
					}
					if (chase.brain.RoofExposed && chase.truck.ShotRoof(ray, reach, out Vector3 roofPoint))
					{
						point = roofPoint;
						reach = Vector3.Distance(origin, point);
						truckHit = exposed = true;
					}
				}
				if ((!truckHit && ammo == null && prop < 0) || StockRaycast(ray, out _, reach, __instance.hitLayers, __instance) ||
					CarTireDamage.Seen(ray, reach, __instance.hitLayers, out _, out _, out _) != null)
				{
					return true;
				}
				if (truckHit)
				{
					__result = point;
					chase.GunHit(__instance, point, ray.direction, exposed);
					SoundController.PlayRandomSoundAtPosition(__instance.bulletCollisionSounds, point, 0.6f, 25f, 500f);
					return false;
				}

				__result = ray.GetPoint(reach);
				if (prop >= 0)
				{
					chase.BreakProp(prop);
				}
				else
				{
					float distance = chase.path.Project(chase.manager.playerCarController.transform.position, chase.playerDistance);
					ammo.ClaimAmmo(chase.manager.playerCarlink, distance, __instance);
				}
				if (__instance.bulletHitEffect != null)
				{
					Object.Instantiate(__instance.bulletHitEffect, __result, Quaternion.LookRotation(-ray.direction));
				}
				return false;
			}

			/// <summary>The RPG mod's launcher sends a rocket, not a ray: its blast is <see cref="RocketBlast"/>'s business.</summary>
			private static bool IsRocket(Gun gun) => gun != null && gun.GetType().Name == "RpgLauncher";

			private static void Postfix(Gun __instance, Vector3 origin, Vector3 direction, ref Vector3 __result)
			{
				BossChase chase = current;
				if (!Active(__instance, chase) || !chase.brain.TruckTarget || !chase.truck.gameObject.activeSelf)
				{
					return;
				}
				Ray ray = new Ray(origin, direction.normalized);
				float reach = (__result - origin).magnitude;
				if (chase.truck.ShotTruck(ray, reach, out Vector3 shell, out _))
				{
					__result = shell;
					chase.GunHit(__instance, shell, ray.direction, exposed: true);
				}
			}
		}

		[HarmonyPatch]
		private static class ChaseGrip
		{
			private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
			{
				yield return AccessTools.PropertyGetter(typeof(CarControllerNew), nameof(CarControllerNew.frontTireGrip));
				yield return AccessTools.PropertyGetter(typeof(CarControllerNew), nameof(CarControllerNew.rearTireGrip));
			}

			private static void Postfix(CarControllerNew __instance, ref float __result)
			{
				BossChase chase = current;
				if (chase != null && __instance != null && __instance.rb != null && !__instance.rb.isKinematic)
				{
					__result *= chase.effects.Grip(__instance.transform.position, __instance == chase.manager.playerCarController);
				}
			}
		}

		[HarmonyPatch(typeof(CarControllerNew), "FixedUpdate")]
		private static class FrontPassBrakes
		{
			private static void Prefix(CarControllerNew __instance, out (float Engine, float Brake)? __state)
			{
				__state = null;
				BossChase chase = current;
				if (chase == null || __instance != chase.manager.playerCarController ||
					chase.rescue.PlayerInTow || chase.manager.playerCarlink == null || chase.manager.playerCarlink.hp <= 0f ||
					RaceTracker.Ended || GameManager.raceOver || __instance.rb == null || __instance.rb.isKinematic)
				{
					return;
				}
				float ice = chase.LocalFreeze;
				if (ice <= 0f) return;
				__state = (__instance.engineAccel, __instance.brakeAccel);
				__instance.engineAccel *= 1f - ice;
				__instance.brakeAccel = Mathf.Max(__instance.brakeAccel, __instance.carStats.brakeDeccel * ice);
				Vector3 velocity = __instance.rb.linearVelocity;
				__instance.rb.linearVelocity = Vector3.MoveTowards(velocity, Vector3.up * velocity.y, BossBrain.FrontIceBraking * ice * ice * Time.fixedDeltaTime);
			}

			private static void Postfix(CarControllerNew __instance, (float Engine, float Brake)? __state)
			{
				if (__state is { } controls)
				{
					__instance.engineAccel = controls.Engine;
					__instance.brakeAccel = controls.Brake;
				}
			}
		}

		[HarmonyPatch(typeof(EnemyGun), "FireAtTarget")]
		private static class StockAiShots
		{
			private static bool Prefix(EnemyController ___enemyController) => !IsWorkshopAlly(___enemyController);
		}

		[HarmonyPatch(typeof(EnemyGun), "Update")]
		private static class StockAiTargeting
		{
			private static bool Prefix(EnemyController ___enemyController) => !IsWorkshopAlly(___enemyController);
		}

		[HarmonyPatch(typeof(EnemyController), nameof(EnemyController.FollowPath))]
		private static class AllyDriving
		{
			private static bool Prefix(EnemyController __instance, PitGuard ___pitGuard) => !IsWorkshopAlly(__instance) ||
				(!current.rescue.InTow(__instance.carController) && ((___pitGuard != null && ___pitGuard.Braking) ||
				!current.manager.raceStarted || RaceTracker.Ended || GameManager.raceOver || !current.allies.Drive(__instance)));
		}

		[HarmonyPatch(typeof(EnemyController), "DetectStateTransitions")]
		private static class AllyHolding
		{
			private static void Prefix(EnemyController __instance, ref float ___stuckTimer)
			{
				if (IsWorkshopAlly(__instance) && (current.rescue.InTow(__instance.carController) || current.allies.Holding(__instance)))
				{
					// An upright car deliberately waiting for a gap still gets the stock off-road and rollover checks.
					___stuckTimer = 0f;
				}
			}
		}

		// Boss hits are scored from the truck's contact callback. Skip the stock plow's extra scripted impulse on the rig.
		[HarmonyPatch(typeof(Ram), "OnCollisionEnter")]
		private static class PlowContact
		{
			private static bool Prefix(Collision collision) => current == null || !current.truck.OwnsBody(collision.rigidbody);
		}

		private static bool IsWorkshopAlly(EnemyController enemy) =>
			current != null && current.allies != null && enemy != null && enemy.trackManager == current.manager && !IsStandIn(enemy);

		[HarmonyPatch(typeof(StatusInfo), "Update")]
		private static class StatusBoard
		{
			private static bool Prefix(TrackManager ___tm, TextMeshPro ___statusText)
			{
				BossChase chase = current;
				if (chase == null || ___tm != chase.manager || ___statusText == null)
				{
					return true;
				}
				string text = chase.Board(___statusText);
				if (___statusText.text != text)
				{
					___statusText.text = text;
				}
				return false;
			}
		}

		[HarmonyPatch(typeof(LapCounter), "Update")]
		private static class Countdown
		{
			private static bool Prefix(LapCounter __instance, TrackManager ___tm)
			{
				BossChase chase = current;
				if (chase == null || ___tm != chase.manager || __instance.lapCounter == null)
				{
					return true;
				}
				int seconds = Mathf.CeilToInt(chase.brain.TimeLeft);
				string text = chase.brain.Phase is not (BossBrain.State.Cleared or BossBrain.State.Escaped)
					? $"CHASE {seconds / 60}:{seconds % 60:00}"
					: "TO THE EXIT";
				if (__instance.lapCounter.text != text)
				{
					__instance.lapCounter.text = text;
				}
				return false;
			}
		}

		[HarmonyPatch(typeof(RaceOutcomeText), nameof(RaceOutcomeText.Show))]
		private static class Outcome
		{
			private static bool Prefix()
			{
				BossChase chase = current;
				if (chase == null || !chase.manager.lapManager.HasPlayerFinished())
				{
					return true;
				}
				if (chase.role == Role.Host && chase.brain.Phase != BossBrain.State.Cleared && chase.OthersRacing())
				{
					// The rest of the room still fights him: the host's chase carries on (FixedUpdate) and he escapes only once
					// every player is done.
					TextController.EnqueueRandomText(2f, "THE PACK FIGHTS ON");
					return false;
				}
				if (chase.role != Role.Follower)
				{
					chase.brain.Escape();
				}
				chase.ClearBarrels();
				chase.effects.Clear();
				chase.magic.Clear();
				TextController.EnqueueRandomText(2f, chase.brain.Phase == BossBrain.State.Cleared ? "CHASE CLEARED" : "YETI ESCAPED");
				return false;
			}
		}
	}
}
