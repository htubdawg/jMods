using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Gives Stadium's stock drivers a formation behind the truck and a shared rate of fire.</summary>
	internal sealed class WorkshopAllies
	{
		private const float CloseShotRange = 80f, ShotRange = 175f;
		// More drivers get a turn, with the same maximum damage per second for the whole AI pack.
		private const float ShotSpacing = 1.8f;
		private const float RoofShotSpacing = 1.1f;
		private static readonly Vector2[] RoofAimOffsets =
		{
			new Vector2(-0.65f, 0.25f), new Vector2(0.65f, 0.25f), new Vector2(0f, 0.75f),
			new Vector2(-1.2f, -0.25f), new Vector2(1.2f, -0.25f), new Vector2(0f, -0.65f),
		};
		private const float ShotDamage = 2.25f;
		private const float FollowingSpace = 22f;
		private const float LaunchPace = 44f;
		private const float FinishCruise = 90f;
		private const int AmmoCapacity = 7;
		private static readonly float[] Lanes = { -2.2f, -BarrelRules.LaneWidth, BarrelRules.LaneWidth };
		private readonly List<Driver> drivers = new List<Driver>(TestRoute.GridSize - 1);
		private readonly RaycastHit[] sight = new RaycastHit[24];
		private readonly ChasePath path;
		private readonly BossBrain brain;
		private readonly BossTruck truck;
		private readonly ChaseBarrel[] barrels;
		private readonly ChaseEffects effects;
		private readonly Rng aimRng;
		private float rearDistance, nextShot;
		private bool roofAmmoIssued, coverAmmoIssued;
		private int firingSlot;
		private int roofProbeSlot;
		private Driver collector;
		// Where the collector is heading: the ammo barrel's place, or its expected stop during the wind-up (CollectAmmo).
		private float pickupDistance, pickupLane;
		private Traffic player;
		private IReadOnlyList<Traffic> remotePlayers = Array.Empty<Traffic>();

		internal struct Traffic
		{
			internal float Distance, Lane, Speed, SideSpeed;
			internal bool OnRoad;
		}

		private bool warnedPace;

		private sealed class Driver
		{
			internal EnemyController Enemy;
			internal EnemyGun Gun;
			internal Traffic Position;
			internal float HoldUntil;
			internal float GridLane;
			internal CarPace? Pace;
			internal int Ammo = AmmoCapacity;
		}

		internal WorkshopAllies(ChasePath path, BossBrain brain, BossTruck truck, ChaseBarrel[] barrels, ChaseEffects effects, ulong seed)
		{
			this.path = path;
			this.brain = brain;
			this.truck = truck;
			this.barrels = barrels;
			this.effects = effects;
			aimRng = new Rng(seed ^ 0xD2B74407B1CE6E93UL);
		}

		/// <summary>Measures this machine's own AI drivers (<paramref name="cars"/>: never another player's stand-in) into the pack.</summary>
		internal void Sample(List<EnemyController> cars, CarControllerNew playerCar, float playerDistance, bool playerDriving,
			IReadOnlyList<Traffic> humans, List<float> pack)
		{
			player = playerDriving ? Measure(playerCar, playerDistance) : default;
			remotePlayers = humans;

			// Keep the original slot when a driver is wrecked. Other cars keep their lane assignments.
			foreach (EnemyController enemy in cars)
			{
				if (enemy == null || !enemy.alive)
				{
					continue;
				}
				int index = DriverIndex(enemy);
				float distance = index >= 0 ? path.Project(enemy.transform.position, drivers[index].Position.Distance) : path.Project(enemy.transform.position);
				Traffic position = Measure(enemy.carController, distance);
				if (index < 0)
				{
					index = drivers.Count;
				drivers.Add(new Driver { Enemy = enemy, Gun = enemy.GetComponentInChildren<EnemyGun>(true),
					GridLane = Mathf.Sign(position.Lane) * TestRoute.GridLaneOffset });
				}
				drivers[index].Position = position;
				drivers[index].Pace ??= MeasurePace(enemy);
				pack.Add(distance);
			}
		}

		private CarPace? MeasurePace(EnemyController enemy)
		{
			try
			{
				CarStats stats = enemy.carController != null ? enemy.carController.carStats : null;
				if (stats == null)
				{
					return null;
				}
				return CarPace.From(stats.speedMultiplier, stats.engineAccel * Mathf.Max(0f, enemy.accelMultiplier), Ratios(stats.gearbox),
					Torque(stats.torqueCurve), stats.tireGrip * stats.weatherHandling.Apply(Track.RoadGrip), stats.downForce, stats.airDrag, stats.rollingFriction);
			}
			catch (Exception e)
			{
				WarnPace(e);
				return null;
			}
		}

		private void WarnPace(Exception e)
		{
			if (!warnedPace)
			{
				warnedPace = true;
				Mod.Log.LogWarning("Santa's Workshop could not read an ally's stats for cornering: " + e.Message);
			}
		}

		private static float[] Ratios(Gearbox gearbox)
		{
			if (gearbox == null)
			{
				return new[] { 1f };
			}
			if (gearbox.IsCvt)
			{
				// A belt: any ratio between its ends, sampled finely enough for the best-gear search.
				float[] belt = new float[9];
				for (int i = 0; i < belt.Length; i++)
				{
					belt[i] = Mathf.Lerp(gearbox.cvtShortest, gearbox.cvtTallest, i / 8f);
				}
				return belt;
			}
			return gearbox.forward != null && gearbox.forward.Length > 0 ? (float[])gearbox.forward.Clone() : new[] { 1f };
		}

		private static float[] Torque(AnimationCurve curve)
		{
			float[] samples = new float[21];
			for (int i = 0; i < samples.Length; i++)
			{
				samples[i] = curve != null && curve.length > 0 ? curve.Evaluate(i / 20f) : 1f;
			}
			return samples;
		}

		private int DriverIndex(EnemyController enemy)
		{
			for (int i = 0; i < drivers.Count; i++)
			{
				if (drivers[i].Enemy == enemy)
				{
					return i;
				}
			}
			return -1;
		}

		/// <summary>Use the driver's own lap history when a phase tow starts, even far behind the truck.</summary>
		internal float DistanceOf(EnemyController enemy)
		{
			int index = DriverIndex(enemy);
			return index >= 0 ? path.Project(enemy.transform.position, drivers[index].Position.Distance) : path.Project(enemy.transform.position);
		}

		internal void Relocated(EnemyController enemy, float distance)
		{
			int index = DriverIndex(enemy);
			if (index >= 0)
			{
				drivers[index].Position = Measure(enemy.carController, distance);
			}
		}

		internal bool Holding(EnemyController enemy)
		{
			int index = DriverIndex(enemy);
			return index >= 0 && Time.fixedTime < drivers[index].HoldUntil && enemy.transform.up.y > 0.75f &&
				brain.Phase is not (BossBrain.State.Cleared or BossBrain.State.Escaped);
		}

		private Traffic Measure(CarControllerNew car, float distance)
		{
			var (point, forward) = path.Sample(distance);
			Vector3 offset = car.transform.position - point;
			Vector3 right = Vector3.Cross(Vector3.up, forward);
			Vector3 velocity = car.rb == null ? Vector3.zero : car.rb.linearVelocity;
			float lane = Vector3.Dot(offset, right);
			return new Traffic
			{
				Distance = distance,
				Lane = lane,
				OnRoad = Mathf.Abs(lane) < TestRoute.HalfWidth + 2f && Mathf.Abs(offset.y) < 5f,
				Speed = Vector3.Dot(velocity, forward),
				SideSpeed = Vector3.Dot(velocity, right),
			};
		}

		internal bool Drive(EnemyController enemy)
		{
			int index = DriverIndex(enemy);
			if (index < 0)
			{
				return false;
			}

			Driver teammate = drivers[index];
			Traffic car = teammate.Position;
			float lookAhead = 23f + Mathf.Max(0f, car.Speed) * 0.23f;
			if (brain.Phase is BossBrain.State.Cleared or BossBrain.State.Escaped)
			{
				// The Arctic exit still shares the fork approach with the Frozen Lake lap. Keep live-route steering
				// through the finish before giving control back to the stock racing line in the runoff.
				if (car.Distance >= path.Finish + 15f)
				{
					return false;
				}
				float cruise = brain.TruckGone ? FinishCruise : Mathf.Max(0f, brain.Speed + (rearDistance - 67f - car.Distance) * 0.9f);
				DriveAt(teammate, Lanes[index % Lanes.Length], lookAhead, cruise);
				return true;
			}
			if (brain.Launching)
			{
				// Start driving with the green light, leaving the center lane open for the truck.
				DriveAt(teammate, teammate.GridLane, lookAhead, LaunchPace);
				return true;
			}
			bool exposed = brain.CanDamage;
			bool roof = brain.RoofExposed;
			// A little more distance behind the trailer lets low-mounted guns see over its rear roof edge.
			float standOff = (roof ? 46f : exposed ? 36f : 67f) + (roof ? 18f : 25f) * (index / Lanes.Length);
			float lane = roof && index % Lanes.Length == 0 ? (index == 0 ? -15f : 15f) : Lanes[index % Lanes.Length];
			bool collecting = collector == teammate;
			float pickup = pickupDistance;
			if (collecting)
			{
				lane = pickupLane;
				standOff = Mathf.Min(standOff, rearDistance - pickup - 5f);
				// Enter the pickup lane before accelerating through the barrel.
				if (Mathf.Abs(car.Lane - lane) > 4f)
				{
					lookAhead = Mathf.Min(lookAhead, Mathf.Max(12f, (pickup - car.Distance) * 0.65f));
				}
			}
			else if (Hazard(car.Distance - 10f, car.Distance + lookAhead + 20f, lane))
			{
				lane = OpenLane(car.Distance - 10f, car.Distance + lookAhead + 20f, lane);
			}
			if (car.Distance > rearDistance - 15f)
			{
				// An overshoot stays alongside the truck in a passing lane while the truck pulls away.
				lane = car.Lane > 0f ? BarrelRules.LaneWidth : -BarrelRules.LaneWidth;
			}

			float target = Mathf.Max(0f, brain.Speed + (rearDistance - standOff - car.Distance) * 0.9f);
			DriveAt(teammate, lane, lookAhead, target);
			return true;
		}

		private void DriveAt(Driver teammate, float lane, float lookAhead, float target)
		{
			Traffic car = teammate.Position;
			EnemyController enemy = teammate.Enemy;
			// Shorten the chord through bends. When recovering, steer back to the center before resuming lane changes.
			float radius = path.Course.CornerRadius(car.Distance + lookAhead * 0.5f);
			lookAhead = Mathf.Min(lookAhead, Mathf.Max(18f, radius * 0.24f));
			if (!car.OnRoad)
			{
				lane = 0f;
				lookAhead = Mathf.Min(lookAhead, 24f);
			}
			if (CrossesPlayer(car, player, lane) || CrossesRemotePlayer(car, lane))
			{
				lane = car.Lane;
			}
			target = YieldToPlayer(target, car, player, lane);
			foreach (Traffic human in remotePlayers)
			{
				target = YieldToPlayer(target, car, human, lane);
			}
			foreach (Driver driver in drivers)
			{
				if (driver.Enemy != null && driver.Enemy != enemy && driver.Enemy.alive)
				{
					target = TrafficLimit(target, car, driver.Position, lane);
				}
			}
			Vector3 aim = path.Sample(car.Distance + lookAhead, lane).Point - enemy.transform.position;
			float angle = Vector3.SignedAngle(enemy.transform.forward, aim, Vector3.up);
			bool holding = target < 4f && Mathf.Abs(angle) < 35f && Mathf.Abs(car.Lane) < TestRoute.HalfWidth - 3f;
			teammate.HoldUntil = holding ? Time.fixedTime + 2f * Time.fixedDeltaTime : 0f;
			enemy.carController.steeringAngleDeg = Mathf.Clamp(angle, -45f, 45f);
			if (teammate.Pace is CarPace pace)
			{
				// The stock racing line describes the nominal route. The live fork and current lap decide the bend ahead.
				float braking = Mathf.Clamp(enemy.carController.carStats.brakeDeccel * 0.75f, 12f, 40f);
				target = Mathf.Min(target, pace.AllySpeedLimit(path.Course, car.Distance, lane, Physics.gravity.magnitude, braking));
				target = Mathf.Min(target, Mathf.Lerp(pace.TopSpeed, 20f, Mathf.InverseLerp(18f, 60f, Mathf.Abs(angle))));
				enemy.DriveTowardsSpeed(target / 0.85f);
			}
			else
			{
				enemy.DriveTowardsSpeed(Mathf.Min(target / 0.85f, enemy.GetIdealSpeedHere()));
			}
		}

		/// <summary>The roof Yeti's ice walls (the finale), steered round as a marked lane is.</summary>
		internal RoofMagic Magic;

		private bool Hazard(float start, float end, float lane) =>
			barrels[0].WarnsLane(start, end, lane) || barrels[1].WarnsLane(start, end, lane) || effects.IceInLane(path, start, end, lane) ||
			(Magic != null && Magic.Blocks(start, end, lane));

		private float OpenLane(float start, float end, float preferred)
		{
			float best = preferred;
			float closest = float.PositiveInfinity;
			foreach (float lane in Lanes)
			{
				float change = Mathf.Abs(lane - preferred);
				if (change < closest && !Hazard(start, end, lane))
				{
					best = lane;
					closest = change;
				}
			}
			return best;
		}

		/// <summary>
		/// Reserve the barrel for any human who can reach it. Otherwise send one low-ammo ally, and require that ally to touch it.
		/// During wind-up, <paramref name="untilThrow"/> gives the time before release.
		/// </summary>
		internal void CollectAmmo(float untilThrow)
		{
			ChaseBarrel barrel = barrels[0];
			if (!barrel.AmmoPickup(out float distance, out float lane, out float timeLeft, untilThrow))
			{
				barrel = barrels[1];
				if (!barrel.AmmoPickup(out distance, out lane, out timeLeft, untilThrow))
				{
					collector = null;
					return;
				}
			}

			// Before the throw everybody keeps driving: arrivals are judged from where each car will be at the throw.
			float wait = float.IsNaN(untilThrow) ? 0f : untilThrow;
			pickupDistance = distance;
			pickupLane = lane;
			float human = player.OnRoad
				? wait + BarrelRules.ApproachTime(player.Distance + player.Speed * wait, player.Lane, player.Speed, distance, lane)
				: float.PositiveInfinity;
			foreach (Traffic other in remotePlayers)
			{
				human = Mathf.Min(human, wait + BarrelRules.ApproachTime(other.Distance + other.Speed * wait, other.Lane, other.Speed, distance, lane));
			}
			if (BarrelRules.ReserveAmmoForHuman(human, timeLeft))
			{
				collector = null;
				return;
			}
			if (collector != null && !Able(collector, distance, lane, timeLeft, wait, out _))
			{
				collector = null;
			}
			if (collector == null)
			{
				float best = float.PositiveInfinity;
				int fewest = int.MaxValue;
				foreach (Driver driver in drivers)
				{
					if (!Able(driver, distance, lane, timeLeft, wait, out float arrival))
					{
						continue;
					}
					if (driver.Ammo < fewest || (driver.Ammo == fewest && arrival < best))
					{
						collector = driver;
						fewest = driver.Ammo;
						best = arrival;
					}
				}
			}
			if (collector != null && barrel.TryAllyPickup(collector.Enemy.carController, collector.Position.Distance))
			{
				collector.Ammo = AmmoCapacity;
				collector = null;
				Mod.Info("A Workshop AI teammate collected an ammo barrel.");
			}
		}

		/// <summary>
		/// Can this low-ammo teammate reach the barrel before it blows? <paramref name="arrival"/> is seconds from now,
		/// judged from where it will be at the throw, <paramref name="wait"/> seconds away (it keeps driving through the wind-up).
		/// </summary>
		private static bool Able(Driver driver, float distance, float lane, float timeLeft, float wait, out float arrival)
		{
			arrival = float.PositiveInfinity;
			if (driver.Ammo > BarrelRules.AllyRefillAt || !driver.Position.OnRoad || driver.Enemy == null || !driver.Enemy.alive || !driver.Enemy.canMove)
			{
				return false;
			}
			Traffic car = driver.Position;
			arrival = wait + BarrelRules.ApproachTime(car.Distance + car.Speed * wait, car.Lane, car.Speed, distance, lane);
			return arrival < timeLeft;
		}

		internal bool RefillFromGift(EnemyController ally)
		{
			int index = DriverIndex(ally);
			if (index < 0 || drivers[index].Ammo >= AmmoCapacity)
			{
				return false;
			}
			drivers[index].Ammo = AmmoCapacity;
			Mod.Info("A Workshop AI teammate collected a resupply gift.");
			return true;
		}

		private static float TrafficLimit(float target, Traffic car, Traffic lead, float lane)
		{
			float gap = lead.Distance - car.Distance;
			if (!lead.OnRoad || gap <= 0f || gap > 50f ||
				(Mathf.Abs(car.Lane - lead.Lane) > 7f && Mathf.Abs(lane - lead.Lane) > 7f))
			{
				return target;
			}
			return Mathf.Min(target, Mathf.Max(0f, lead.Speed + (gap - FollowingSpace) * 1.2f));
		}

		private bool CrossesRemotePlayer(Traffic car, float lane)
		{
			foreach (Traffic human in remotePlayers)
			{
				if (CrossesPlayer(car, human, lane))
				{
					return true;
				}
			}
			return false;
		}

		private static float YieldToPlayer(float target, Traffic car, Traffic human, float lane)
		{
			float gap = human.Distance - car.Distance;
			if (!human.OnRoad || gap <= 0f || gap > 190f) return target;
			float projected = human.Lane + human.SideSpeed * 0.85f;
			float left = Math.Min(human.Lane, projected) - 8.5f, right = Math.Max(human.Lane, projected) + 8.5f;
			if (Math.Max(car.Lane, lane) < left || Math.Min(car.Lane, lane) > right) return target;
			return Mathf.Min(target, CarPace.PlayerFollowingLimit(gap, human.Speed));
		}

		/// <summary>Hold the current line if a human beside us or closing from behind would be in the lane change.</summary>
		private static bool CrossesPlayer(Traffic car, Traffic human, float lane)
		{
			const float LookAhead = 0.95f;
			const float SideClearance = 8.5f;
			if (!human.OnRoad || Mathf.Abs(lane - car.Lane) < 1f)
			{
				return false;
			}
			float gap = human.Distance - car.Distance;
			float projectedGap = gap + (human.Speed - car.Speed) * LookAhead;
			float side = Mathf.Sign(lane - car.Lane);
			float across = (human.Lane - car.Lane) * side;
			float projectedAcross = across + human.SideSpeed * side * LookAhead;
			return Mathf.Min(gap, projectedGap) <= 28f && Mathf.Max(gap, projectedGap) >= -28f &&
				Mathf.Max(across, projectedAcross) >= -SideClearance &&
				Mathf.Min(across, projectedAcross) <= Mathf.Abs(lane - car.Lane) + SideClearance;
		}

		/// <summary>The teammate whose shot <see cref="Attack"/> last returned (for the results).</summary>
		internal EnemyController LastShooter { get; private set; }

		/// <summary>Each teammate with its distance along the drive (for the results' finish times).</summary>
		internal void Each(Action<EnemyController, float> visit)
		{
			foreach (Driver driver in drivers)
			{
				if (driver.Enemy != null)
				{
					visit(driver.Enemy, driver.Position.Distance);
				}
			}
		}

		internal float Attack()
		{
			LastShooter = null;
			rearDistance = path.Project(truck.RearPoint, brain.Distance);
			bool roof = brain.RoofExposed;
			if (roof && truck.RoofSeated && (!roofAmmoIssued || brain.RoofCover && !coverAmmoIssued))
			{
				roofAmmoIssued = true;
				coverAmmoIssued |= brain.RoofCover;
				foreach (Driver driver in drivers) driver.Ammo = AmmoCapacity;
				Mod.Info(brain.RoofCover ? "Workshop allies reloaded when the roof Yeti raised the ice cover." :
					"Workshop allies reloaded for the roof Yeti phase.");
			}
			if (!brain.CanDamage || brain.Elapsed < nextShot)
			{
				return 0f;
			}

			for (int offset = 0; offset < drivers.Count; offset++)
			{
				int index = ((roof ? roofProbeSlot : firingSlot) + offset) % drivers.Count;
				Driver driver = drivers[index];
				EnemyController enemy = driver.Enemy;
				float gap = rearDistance - driver.Position.Distance;
				if (driver.Ammo == 0 || enemy == null || !enemy.alive || !enemy.canMove || gap <= 12f || gap > ShotRange)
				{
					continue;
				}
				EnemyGun gun = driver.Gun;
				Vector3 origin = gun != null && gun.gunMount != null ? gun.gunMount.position :
					enemy.transform.TransformPoint(0f, 2.3f, 4.5f);
				// In the finale the Yeti in the bay hides: teammates shoot at the one on the roof.
				Vector3 target = brain.TruckTarget ? truck.TruckAimPoint : roof ? truck.RoofAimPoint : truck.AimPoint;
				Vector3 direction = (target - origin).normalized;
				Vector3 hit;
				bool exposed;
				bool clear;
				if (brain.TruckTarget)
				{
					exposed = truck.ShotTruck(new Ray(origin, direction), ShotRange, out hit, out _);
					clear = exposed && CanFire(enemy, origin, direction, hit);
				}
				else if (roof)
				{
					roofProbeSlot = (index + 1) % drivers.Count;
					clear = FindRoofShot(enemy, origin, target, out hit);
				}
				else
				{
					clear = truck.Shot(new Ray(origin, direction), ShotRange, brain.BayExposed, out hit, out exposed) &&
						exposed && CanFire(enemy, origin, direction, hit);
				}
				if (!clear)
				{
					if (roof)
					{
						// A covered Yeti can fail every ray. Spread those misses over separate physics steps.
						nextShot = brain.Elapsed + 0.05f;
						return 0f;
					}
					continue;
				}
				driver.Ammo--;
				firingSlot = (index + 1) % drivers.Count;
				nextShot = brain.Elapsed + (roof ? RoofShotSpacing : ShotSpacing);
				float distance = Vector3.Distance(origin, hit);
				float accuracy = Mathf.Lerp(1f, 0.35f, Mathf.InverseLerp(CloseShotRange, ShotRange, distance));
				ulong roll = aimRng.Next();
				bool landed = (roll >> 40) * (1f / (1 << 24)) < accuracy;
				Vector3 miss = enemy.transform.right * ((roll & 1UL) == 0 ? 7f : -7f);
				effects.AllyShot(origin, landed ? hit : hit + miss);
				if (gun != null && gun.shootSounds?.Length > 0)
				{
					SoundController.PlayRandomSoundAtPosition(gun.shootSounds, origin, gun.shootSoundVolume, 25f, 500f);
				}
				Mod.Info($"Workshop ally {enemy.name} fired at {distance:0} units ({accuracy:P0} accuracy): {(landed ? "hit" : "miss")}.");
				if (!landed)
				{
					return 0f;
				}
				LastShooter = enemy;
				return ShotDamage;
			}
			if (roof) nextShot = brain.Elapsed + 0.10f;
			return 0f;
		}
		private bool FindRoofShot(EnemyController enemy, Vector3 origin, Vector3 chest, out Vector3 hit)
		{
			Vector3 head = truck.RoofHeadAimPoint;
			if (RoofShot(enemy, origin, head, out hit) || RoofShot(enemy, origin, chest, out hit)) return true;
			Vector3 right = Vector3.Cross(Vector3.up, truck.Rearward);
			Vector3 torso = Vector3.Lerp(chest, head, 0.35f);
			foreach (Vector2 offset in RoofAimOffsets)
			{
				Vector3 bias = right * offset.x + Vector3.up * offset.y;
				if (RoofShot(enemy, origin, head + bias, out hit) || RoofShot(enemy, origin, torso + bias, out hit)) return true;
			}
			return false;
		}

		private bool RoofShot(EnemyController enemy, Vector3 origin, Vector3 target, out Vector3 hit)
		{
			Vector3 direction = (target - origin).normalized;
			var ray = new Ray(origin, direction);
			hit = default;
			return AimsAt(enemy, direction, 0.66f) && truck.ShotRoof(ray, ShotRange, out hit) &&
				!truck.Shot(ray, Vector3.Distance(origin, hit), false, out _, out _) &&
				ClearShot(enemy, origin, direction, Vector3.Distance(origin, hit));
		}

		private bool CanFire(EnemyController enemy, Vector3 origin, Vector3 direction, Vector3 hit, float floor = 0.80f)
		{
			return AimsAt(enemy, direction, floor) &&
				ClearShot(enemy, origin, direction, Vector3.Distance(origin, hit));
		}

		private static bool AimsAt(EnemyController enemy, Vector3 direction, float floor) =>
			Vector3.Dot(enemy.transform.forward, Vector3.ProjectOnPlane(direction, Vector3.up).normalized) >= floor;

		private bool ClearShot(EnemyController shooter, Vector3 origin, Vector3 direction, float distance)
		{
			bool rear = truck.UsesRearGeometry(new Ray(origin, direction));
			int count = Physics.RaycastNonAlloc(origin, direction, sight, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
			for (int i = 0; i < count; i++)
			{
				Collider collider = sight[i].collider;
				bool alreadyTested = brain.TruckTarget ? truck.OwnsBody(collider.attachedRigidbody) : rear && truck.IsTrailerProxy(collider);
				bool self = collider.attachedRigidbody != null && collider.attachedRigidbody == shooter.carController.rb;
				if (!self && !collider.transform.IsChildOf(shooter.transform) && !alreadyTested)
				{
					return false;
				}
			}
			return count < sight.Length;
		}
	}
}
