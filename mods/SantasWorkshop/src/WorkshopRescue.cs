using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HalfGripTools;
using HarmonyLib;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// Returns wrecked and trailing drivers to the pack and pulls the field to the next start between phases. Each machine moves the
	/// cars it owns. Stand-ins keep their Multiplayer poses and get cosmetic reindeer.
	/// </summary>
	internal sealed class WorkshopRescue : MonoBehaviour
	{
		private const float WreckPause = 1.2f;
		private const float MaximumTowDistance = 310f;
		private static readonly float[] TowLanes = { -BarrelRules.LaneWidth, BarrelRules.LaneWidth, 0f };
		private static WorkshopRescue current;

		private readonly List<Rescue> rescues = new List<Rescue>(TestRoute.GridSize);
		private readonly List<ReindeerTeam.Flight> flights = new List<ReindeerTeam.Flight>();
		private TrackManager manager;
		private ChasePath path;
		private ReindeerTeam reindeer;
		private BossTruck truck;
		private Func<float> towLimit;
		private Action<CarControllerNew, EnemyController, float> carReleased;
		private readonly List<float> tail = new List<float>(TestRoute.GridSize);
		private readonly List<float> tailSpeeds = new List<float>(TestRoute.GridSize);
		private readonly Dictionary<EnemyController, ReindeerTeam.Flight> remoteTeams = new Dictionary<EnemyController, ReindeerTeam.Flight>();
		private readonly Dictionary<EnemyController, (Rigidbody Body, RigidbodyInterpolation Mode)> remoteTowInterpolation =
			new Dictionary<EnemyController, (Rigidbody, RigidbodyInterpolation)>();
		private readonly List<EnemyController> endedTeams = new List<EnemyController>();
		private readonly List<TowClearance.Vehicle> vehiclePoses = new List<TowClearance.Vehicle>(TestRoute.GridSize);
		private readonly Dictionary<CarControllerNew, VehicleSample> vehicleSamples = new Dictionary<CarControllerNew, VehicleSample>();

		private struct VehicleSample
		{
			internal BoxCollider Collider;
			internal Vector3 Center;
			internal float Time;
		}

		private sealed class Rescue
		{
			internal CarControllerNew Car;
			internal EnemyController Ally;
			internal ReindeerTeam.Flight Team;
			internal float Wait, WreckDistance, Distance, Lane, Stride;
			internal bool Transfer;
			internal int Slot;
			internal float TransferAge;
			internal PhaseFlight Flight;
			internal float CatchupFlightTime;
			internal TowRules.Pickup Pickup;
			internal LoopCourse.RewardTowRoute RewardRoute;
			internal Vector3 TowVelocity, FlightCorrection;
			internal Quaternion PickupHeading;
			internal (float Pitch, float Bank) FlightTilt;
			internal float WheelSpeed;
			/// <summary>Wreck recovery repairs damage. A healthy car keeps its condition during a phase tow.</summary>
			internal bool Wrecked = true;
			internal bool HadCollisions;
			internal CollisionDetectionMode CollisionMode;
			internal RigidbodyInterpolation Interpolation;
		}

		internal void Setup(TrackManager track, ChasePath route, Shader shader, BossTruck bossTruck, Func<float> frontLimit,
			Action<CarControllerNew, EnemyController, float> onCarReleased)
		{
			reindeer = new ReindeerTeam(shader);
			manager = track;
			path = route;
			truck = bossTruck;
			towLimit = frontLimit;
			carReleased = onCarReleased;
			current = this;
		}

		private bool Running => isActiveAndEnabled && manager != null && manager.raceStarted &&
			!RaceTracker.Ended && !GameManager.raceOver && BossChase.Running;

		internal bool PlayerInTow => IsTowed(manager.playerCarController);
		internal bool InTow(CarControllerNew car) => car != null && IsTowed(car);

		/// <summary>
		/// The reindeer take this machine's wrecked driver in place of the Multiplayer mod's own wreck flow (<see cref="RoomWrecks"/>):
		/// otherwise its respawn snaps the car back to the wreck spot mid-tow.
		/// </summary>
		internal static bool HandlesLocalWreck => current != null && current.Running && current.manager.playerCarController != null &&
			current.manager.playerCarController.rb != null;

		/// <summary>In a room only this machine's driver is towed here: stand-ins are their owners', the host's AI the room's.</summary>
		private static bool InRoom => Net.InRoom;

		private void FixedUpdate()
		{
			if (!Running)
			{
				if (rescues.Count != 0)
				{
					CancelRescues();
				}
				return;
			}

			try
			{
				float dt = Time.fixedDeltaTime;
				Step(dt);
				UpdateTowWheels(dt);
			}
			catch (Exception error)
			{
				Mod.Log.LogWarning("Workshop reindeer rescue stopped: " + error);
				enabled = false;
			}
		}

		private void LateUpdate()
		{
			if (manager == null || (rescues.Count == 0 && remoteTeams.Count == 0 && flights.Count == 0))
			{
				return;
			}
			try
			{
				DrawTows(Time.deltaTime);
			}
			catch (Exception error)
			{
				Mod.Log.LogWarning("Workshop reindeer playback stopped: " + error);
				enabled = false;
			}
		}

		private void DrawTows(float dt)
		{
			// Read all the displayed poses together after the local tows and the room stand-ins have moved.
			vehiclePoses.Clear();
			vehiclePoses.AddRange(truck.WreckBounds);
			SampleVehicle(manager.playerCarController);
			foreach (EnemyController enemy in manager.Enemies)
			{
				if (enemy != null)
				{
					SampleVehicle(enemy.carController);
				}
			}
			foreach (Rescue rescue in rescues)
			{
				if (rescue.Car != null && rescue.Team != null)
				{
					DrawAttached(rescue.Team, rescue.Car.transform, rescue.Stride, dt);
				}
			}
			foreach (var pair in remoteTeams)
			{
				if (pair.Key != null)
				{
					DrawAttached(pair.Value, pair.Key.transform, Time.time, dt);
				}
			}
			foreach (ReindeerTeam.Flight team in flights)
			{
				team.DrawDeparture(vehiclePoses, dt);
			}
		}

		private void SampleVehicle(CarControllerNew car)
		{
			if (car == null || !car.gameObject.activeInHierarchy)
			{
				return;
			}
			bool seen = vehicleSamples.TryGetValue(car, out VehicleSample sample);
			if (!seen)
			{
				sample.Collider = car.GetComponent<BoxCollider>();
				if (sample.Collider == null && car.rb != null)
				{
					sample.Collider = car.rb.GetComponent<BoxCollider>();
				}
			}
			BoxCollider box = sample.Collider;
			Transform frame = box != null ? box.transform : car.transform;
			Vector3 center = frame.TransformPoint(box != null ? box.center : Vector3.up);
			Vector3 half = box != null ? box.size * 0.5f : new Vector3(3.1f, 2f, 7.8f);
			half.y += 0.55f; // Allow for tires, attachments and suspension movement around the chassis box.
			var bounds = new TowClearance.Box(center, frame.TransformVector(Vector3.right * half.x),
				frame.TransformVector(Vector3.up * half.y), frame.TransformVector(Vector3.forward * half.z));
			float time = Time.time;
			float elapsed = time - sample.Time;
			Vector3 velocity = seen && elapsed > 0f && elapsed < 0.15f
				? Vector3.ClampMagnitude((center - sample.Center) / elapsed, 500f)
				: car.rb != null && !car.rb.isKinematic ? car.rb.linearVelocity : Vector3.zero;
			vehiclePoses.Add(new TowClearance.Vehicle(bounds, car.transform.forward, velocity));
			sample.Center = center;
			sample.Time = time;
			vehicleSamples[car] = sample;
		}

		private void DrawAttached(ReindeerTeam.Flight team, Transform car, float stride, float dt) =>
			team.Draw(car.position + Vector3.up * 1.1f, car.rotation, stride, true, vehiclePoses, dt);

		private void Step(float dt)
		{
			// Without the room patch the Multiplayer mod respawns the car itself; a fetch brings it back to the pack afterwards.
			if (manager.playerCarlink != null && manager.playerCarlink.hp <= 0f && (!InRoom || RoomWrecks.Patched))
			{
				Watch(manager.playerCarController, null);
			}
			if (!InRoom)
			{
				foreach (EnemyController enemy in manager.Enemies)
				{
					if (enemy != null && !enemy.alive)
					{
						Watch(enemy.carController, enemy);
					}
				}
			}

			for (int i = 0; i < rescues.Count;)
			{
				Rescue rescue = rescues[i];
				if (rescue.Car == null || (rescue.Team == null && rescue.Ally == null && rescue.Wrecked && manager.playerCarlink.hp > 0f))
				{
					rescue.Team?.Destroy();
					rescues.RemoveAt(i);
				}
				else if (!rescue.Transfer && Advance(rescue, dt))
				{
					rescues.RemoveAt(i);
				}
				else
				{
					i++;
				}
			}
		}

		private void Watch(CarControllerNew car, EnemyController ally)
		{
			if (car != null && car.rb != null && FindRescue(car) == null)
			{
				rescues.Add(new Rescue { Car = car, Ally = ally, Wait = WreckPause });
			}
		}

		private Rescue FindRescue(CarControllerNew car)
		{
			foreach (Rescue rescue in rescues)
			{
				if (rescue.Car == car)
				{
					return rescue;
				}
			}
			return null;
		}

		private bool IsTowed(CarControllerNew car) => FindRescue(car)?.Team != null;

		private void UpdateTowWheels(float dt)
		{
			CarLink link = manager.playerCarlink;
			if (link == null || link.cc == null || FindRescue(link.cc) is not { Team: not null } rescue)
			{
				return;
			}
			float ratio = 0f;
			if (link.sa != null && link.sa.inGear)
			{
				Gearbox gearbox = link.gearbox;
				ratio = Mathf.Abs(gearbox.IsCvt
					? gearbox.CvtRatio(rescue.WheelSpeed, link.speedMultiplier, link.sa.gear < 0)
					: gearbox.Ratio(link.sa.gear));
			}
			float redline = ratio > 0.01f ? Mathf.Min(180f, link.speedMultiplier / ratio) : 0f;
			if (link.sa != null && link.sa.gear < 0)
			{
				redline = -redline;
			}
			rescue.WheelSpeed = TowRules.FreeWheelSpeed(rescue.WheelSpeed, redline, Mathf.Clamp01(link.engineLoad), link.cc.brakeAccel, dt);
		}

		/// <summary>
		/// The velocity the Multiplayer mod should send for <paramref name="body"/>: a towed car's tow velocity, since its kinematic
		/// body's own velocity isn't the tow's (see <see cref="RoomTowVelocity"/>); otherwise the body's.
		/// </summary>
		internal static Vector3 SentVelocity(Rigidbody body)
		{
			if (body == null)
			{
				return Vector3.zero;
			}
			WorkshopRescue rescue = current;
			if (body.isKinematic && rescue != null)
			{
				foreach (Rescue tow in rescue.rescues)
				{
					if (tow.Team != null && tow.Car != null && tow.Car.rb == body)
					{
						return tow.TowVelocity;
					}
				}
			}
			return body.linearVelocity;
		}

		private static Rescue LocalTow(CarControllerNew car)
		{
			WorkshopRescue rescue = current;
			return rescue != null && rescue.manager.playerCarController == car && rescue.FindRescue(car) is { Team: not null } local
				? local : null;
		}

		private bool Advance(Rescue rescue, float dt)
		{
			if (rescue.CatchupFlightTime > 0f && rescue.Stride < rescue.CatchupFlightTime)
			{
				rescue.Stride = Mathf.Min(rescue.Stride + dt, rescue.CatchupFlightTime);
				var (point, forward) = rescue.Flight.Sample(rescue.Stride);
				Rigidbody body = rescue.Car.rb;
				rescue.TowVelocity = (point - body.position) / dt;
				SetPose(body, point, Quaternion.RotateTowards(body.rotation, Quaternion.LookRotation(forward), PhaseFlight.TurnRate * dt));
				return false;
			}

			var (rear, rearSpeed) = PackTail(rescue.Car, tracked: rescue.CatchupFlightTime > 0f);
			float start = rescue.Team != null ? rescue.WreckDistance : path.Project(rescue.Car.transform.position);
			float frontLimit = towLimit();
			float goal = TowRules.Destination(rear, start, path.Finish, frontLimit);
			if (rescue.Team == null)
			{
				rescue.Wait -= dt;
				if (rescue.Wait > 0f)
				{
					return false;
				}

				Hook(rescue, start, goal);
			}

			rescue.Stride += dt;
			float previousDistance = Mathf.Min(rescue.Distance, frontLimit), previousLane = rescue.Lane;
			float towSpeed = TowRules.Speed(rearSpeed);
			rescue.Distance = Mathf.MoveTowards(previousDistance, Mathf.Max(previousDistance, goal), towSpeed * dt);
			bool atTail = rescue.Distance >= goal - 0.1f;
			if (atTail)
			{
				rescue.Lane = Mathf.MoveTowards(rescue.Lane, OpenLane(rescue, rescue.Distance, rescue.Lane), 18f * dt);
			}
			var road = path.Sample(rescue.Distance, rescue.Lane);
			if (rescue.CatchupFlightTime > 0f && LaneClear(rescue, rescue.Distance, rescue.Lane))
			{
				rescue.TransferAge += dt;
			}
			float touchdown = rescue.CatchupFlightTime > 0f ? Mathf.Clamp01(rescue.TransferAge / 1.1f) : 1f;
			float height = Mathf.SmoothStep(TowRules.AirApproachHeight, 1.9f, touchdown);
			Vector3 position = road.Point + Vector3.up * height;
			Quaternion heading = Quaternion.LookRotation(road.Forward, Vector3.up);
			rescue.TowVelocity = (road.Point - path.Sample(previousDistance, previousLane).Point) / dt;
			Rigidbody towBody = rescue.Car.rb;

			if (!atTail || touchdown < 1f || rescue.Stride < TowRules.MinimumTime || !LaneClear(rescue, rescue.Distance, rescue.Lane))
			{
				SetPose(towBody, position, heading);
				return false;
			}

			towBody.position = position;
			towBody.rotation = heading;
			Unhook(rescue, position, road.Forward, TowRules.ReleaseSpeed(rearSpeed), rescue.Distance);
			return true;
		}

		/// <summary>Fly across the loop from the actual pickup, then use the regular moving-pack tow for the handoff.</summary>
		internal bool BeginCatchup(CarControllerNew car, float distance, float frontLimit)
		{
			if (!Running || car.rb == null || car.rb.isKinematic || FindRescue(car) != null ||
				CaptureFlightPickup(car) is not { } pickup)
			{
				return false;
			}
			var (tail, _) = PackTail(car, tracked: true);
			float destination = float.IsPositiveInfinity(tail) || tail < distance + TowRules.PackSpan
				? frontLimit - 45f : Mathf.Min(frontLimit, tail - 25f);
			var tow = new Rescue { Car = car, Wrecked = false, Distance = destination, WreckDistance = distance };
			tow.Lane = OpenLane(tow, destination, TowLanes[0]);
			var road = path.Sample(destination, tow.Lane);
			float span = Vector3.Distance(car.rb.position, road.Point);
			tow.CatchupFlightTime = TowRules.AirCruiseTime(span);
			tow.Flight = new PhaseFlight(pickup, road.Point, road.Forward, tow.CatchupFlightTime);
			BeginTow(tow);
			rescues.Add(tow);
			return true;
		}

		/// <summary>Picks the car up where it stands, no further back than the longest tow, and starts the team pulling.</summary>
		private void Hook(Rescue rescue, float start, float goal)
		{
			float lower = Mathf.Min(goal, Mathf.Max(-TestRoute.Staging + 25f, goal - MaximumTowDistance));
			float distance = Mathf.Clamp(start, lower, goal);
			rescue.WreckDistance = start;
			rescue.Distance = distance;
			rescue.Lane = OpenLane(rescue, distance, TowLanes[rescue.Ally == null ? 0 : 1]);
			BeginTow(rescue);
		}

		internal TowRules.FlightPickup? CaptureFlightPickup(CarControllerNew car, Vector3? remoteVelocity = null)
		{
			if (car == null || car.rb == null)
			{
				return null;
			}
			var rescue = FindRescue(car);
			Vector3 position = car.rb.position;
			Vector3 velocity = remoteVelocity ?? (rescue?.Team != null ? rescue.TowVelocity : car.rb.linearVelocity);
			velocity.y = 0f;
			float speed = velocity.magnitude;
			Vector3 direction = speed >= 2f ? velocity / speed : car.transform.forward;
			return new TowRules.FlightPickup(position.x, position.y, position.z, direction.x, direction.z, Mathf.Min(speed, 220f));
		}

		/// <summary>Pick up a car at its current position and reserve its grid spot for the common release.</summary>
		internal void BeginTransfer(CarControllerNew car, EnemyController ally, float distance, int slot, float frontLimit, PhaseFlight flight, float flightAge)
		{
			if (!Running || car == null || car.rb == null)
			{
				return;
			}
			Rescue rescue = FindRescue(car);
			if (rescue == null)
			{
				if (car.rb.isKinematic)
				{
					return;
				}
				bool wrecked = ally != null ? !ally.alive : manager.playerCarlink != null && manager.playerCarlink.hp <= 0f;
				rescue = new Rescue { Car = car, Ally = ally, Wrecked = wrecked };
				rescues.Add(rescue);
			}
			rescue.Transfer = true;
			rescue.Slot = slot;
			rescue.TransferAge = 0f;
			Vector3 velocity = rescue.Team != null ? rescue.TowVelocity : car.rb.linearVelocity;
			rescue.Flight = flight;
			rescue.RewardRoute = default;
			if (flight != null)
			{
				rescue.FlightCorrection = car.rb.position - flight.Sample(flightAge).Point;
			}
			else
			{
				RecordRewardPickup(rescue, distance, frontLimit, velocity);
			}
			if (rescue.Team == null)
			{
				BeginTow(rescue);
			}
		}

		private void RecordRewardPickup(Rescue rescue, float distance, float frontLimit, Vector3 velocity)
		{
			var car = rescue.Car;
			int slot = rescue.Slot;
			rescue.RewardRoute = path.Course.RewardTowFrom(distance);
			distance = rescue.RewardRoute.PickupDistance;
			var road = path.Sample(distance, tow: rescue.RewardRoute);
			Vector3 offset = car.rb.position - road.Point;
			Vector3 right = Vector3.Cross(Vector3.up, road.Forward);
			float along = distance + Vector3.Dot(offset, road.Forward);
			bool ahead = along > frontLimit;
			float pickupDistance = ahead ? TowRules.LimitTransferDistance(along, frontLimit, slot) : along;
			// A driver who passed the truck is picked up directly into the assigned row behind it.
			float lane = ahead ? TowRules.TransferSlot(0f, slot).Lane : Vector3.Dot(offset, right);
			float height = ahead ? TowRules.CruiseHeight : offset.y;
			rescue.Pickup = new TowRules.Pickup(
				(pickupDistance, lane, height), (Vector3.Dot(velocity, road.Forward), ahead ? 0f : Vector3.Dot(velocity, right),
					ahead ? 0f : velocity.y));
			rescue.PickupHeading = ahead ? Quaternion.LookRotation(path.Sample(pickupDistance, tow: rescue.RewardRoute).Forward, Vector3.up)
				: car.rb.rotation;
		}

		internal void MoveTransfer(float progress, float dt, float frontLimit, float formationFront, int lifts, float? flightGrid, float flightAge)
		{
			var landing = flightGrid.HasValue ? TowRules.AirLandingFront(flightGrid.Value, progress) : 0f;
			for (int i = rescues.Count - 1; i >= 0; i--)
			{
				Rescue rescue = rescues[i];
				if (!rescue.Transfer || rescue.Car == null)
				{
					continue;
				}
				Rigidbody body = rescue.Car.rb;
				var slot = flightGrid.HasValue ? TowRules.TransferSlot(landing, rescue.Slot) : default;
				var (distance, lane, height) = flightGrid.HasValue
					? (slot.Distance, slot.Lane, TowRules.AirLandingHeight(progress))
					: TowRules.TransferPose(rescue.Pickup, formationFront,
						rescue.Slot, TowRules.LiftLevel(lifts, rescue.Slot), progress, rescue.TransferAge, frontLimit);
				var road = path.Sample(distance, lane, rescue.RewardRoute);
				Vector3 position = road.Point + Vector3.up * height;
				Vector3 forward = road.Forward;
				if (rescue.Flight != null && progress <= TowRules.AirLandingStart)
				{
					(position, forward) = rescue.Flight.Sample(flightAge);
				}
				if (rescue.Flight != null && progress < 1f)
				{
					// The host sees remote pickups a little late. Blend from the owner's actual body pose.
					float settled = Mathf.SmoothStep(0f, 1f, rescue.TransferAge / 0.8f);
					position += rescue.FlightCorrection * (1f - settled);
				}
				if (!flightGrid.HasValue)
				{
					position.y += TowClearance.WreckLift(position, truck.WreckBounds);
				}
				Vector3 step = position - body.position;
				Vector3 before = Vector3.ProjectOnPlane(body.rotation * Vector3.forward, Vector3.up);
				Quaternion heading = Quaternion.LookRotation(forward);
				if (flightGrid.HasValue)
				{
					// Use the same steering limit through pickup, turn, runway alignment and release.
					Quaternion from = before.sqrMagnitude > 0.01f ? Quaternion.LookRotation(before) : heading;
					heading = Quaternion.RotateTowards(from, heading, PhaseFlight.TurnRate * dt);
				}
				else if (progress < 1f)
				{
					Vector3 travel = new Vector3(step.x, 0f, step.z);
					Quaternion moving = travel.sqrMagnitude > dt * dt ? Quaternion.LookRotation(travel) : body.rotation;
					heading = Quaternion.Slerp(rescue.PickupHeading, moving, TowRules.PickupBlend(rescue.TransferAge));
				}
				Vector3 horizontal = Vector3.ProjectOnPlane(heading * Vector3.forward, Vector3.up);
				horizontal = horizontal.sqrMagnitude > 0.01f ? horizontal.normalized : road.Forward;
				float yawStep = Vector3.SignedAngle(before, horizontal, Vector3.up);
				float level = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(TowRules.AirLandingStart, 1f, progress));
				rescue.FlightTilt = TowClearance.FlightTilt(step, yawStep, level, rescue.FlightTilt, dt);
				var attitude = TowClearance.FlightBasis(horizontal, rescue.FlightTilt);
				rescue.TowVelocity = step / dt;
				rescue.Stride += Mathf.Clamp(step.magnitude / 72f, dt * 0.6f, dt * 2.5f);
				rescue.TransferAge += dt;
				Quaternion rotation = Quaternion.LookRotation(attitude.Forward, attitude.Up);
				if (progress >= 1f)
				{
					body.position = position;
					body.rotation = rotation;
					float rolloutSpeed = flightGrid.HasValue ? TowRules.TransferRolloutSpeed : TowRules.RewardApproachSpeed;
					Unhook(rescue, position, road.Forward, rolloutSpeed, distance);
					rescues.RemoveAt(i);
				}
				else
				{
					SetPose(body, position, rotation);
				}
			}
		}

		internal void ShowRemoteTeams(bool active, bool follower, float frontLimit, Func<EnemyController, bool> catchingUp)
		{
			endedTeams.Clear();
			foreach (var pair in remoteTeams)
			{
				if (WantsTeam(pair.Key))
				{
					continue;
				}
				if (pair.Key != null)
				{
					Transform car = pair.Key.transform;
					flights.Add(pair.Value);
					StartCoroutine(FlyAway(pair.Value, car.position + Vector3.up * 1.1f, car.forward, Time.time));
				}
				else
				{
					pair.Value.Destroy();
				}
				endedTeams.Add(pair.Key);
			}
			foreach (EnemyController enemy in endedTeams)
			{
				remoteTeams.Remove(enemy);
				if (remoteTowInterpolation.Remove(enemy, out var previous) && previous.Body != null)
				{
					previous.Body.interpolation = previous.Mode;
				}
			}
			foreach (EnemyController enemy in manager.Enemies)
			{
				if (WantsTeam(enemy) && !remoteTeams.ContainsKey(enemy))
				{
					remoteTeams.Add(enemy, reindeer.Launch(transform));
					Rigidbody body = enemy.carController?.rb;
					if (body != null)
					{
						remoteTowInterpolation.Add(enemy, (body, body.interpolation));
						body.interpolation = RigidbodyInterpolation.Interpolate;
					}
				}
			}

			bool WantsTeam(EnemyController enemy)
			{
				if (enemy == null)
				{
					return false;
				}
				bool standIn = BossChase.IsStandIn(enemy);
				return (standIn && catchingUp(enemy)) || (active && (follower || standIn) &&
					(float.IsPositiveInfinity(frontLimit) || path.Project(enemy.transform.position) <= frontLimit));
			}
		}

		private void Unhook(Rescue rescue, Vector3 position, Vector3 forward, float speed, float distance)
		{
			Release(rescue, forward * speed);
			carReleased(rescue.Car, rescue.Ally, distance);
			flights.Add(rescue.Team);
			StartCoroutine(FlyAway(rescue.Team, position + Vector3.up * 1.1f, forward, rescue.Stride));
		}

		/// <summary>
		/// The pack's last car and its speed along the road: the rearmost car still with the leader (<see cref="TowRules.PackTail"/>),
		/// so a straggler far back, wrecked or towed doesn't stand for the pack. Every other car on this machine counts, stand-ins too.
		/// </summary>
		private (float Distance, float Speed) PackTail(CarControllerNew towed, bool tracked)
		{
			tail.Clear();
			tailSpeeds.Clear();
			PointToPoint route = tracked ? Track.RouteFor(manager.lapManager) : null;
			if (manager.playerCarlink != null && manager.playerCarlink.hp > 0f)
			{
				ReadCar(manager.playerCarController, towed, route);
			}
			foreach (EnemyController enemy in manager.Enemies)
			{
				if (enemy != null && enemy.alive)
				{
					ReadCar(enemy.carController, towed, route);
				}
			}
			int last = TowRules.PackTail(tail);
			if (last < 0)
			{
				return (float.PositiveInfinity, 0f);
			}
			return (tail[last], tailSpeeds[last]);
		}

		private void ReadCar(CarControllerNew car, CarControllerNew towed, PointToPoint route)
		{
			if (car == null || car == towed || IsTowed(car) || car.transform.position.y > TowRules.AirApproachHeight)
			{
				return;
			}
			float hint = path.Reference;
			if (route != null && !route.TryDistance(car.gameObject, out hint))
			{
				return;
			}
			float distance = path.Project(car.transform.position, hint);
			tail.Add(distance);
			// A stand-in's body is kinematic: its velocity reads zero, so the tow paces it at the slowest tow speed.
			tailSpeeds.Add(car.rb == null ? 0f : Vector3.Dot(car.rb.linearVelocity, path.Sample(distance).Forward));
		}

		private float OpenLane(Rescue rescue, float distance, float preferred)
		{
			if (LaneClear(rescue, distance, preferred))
			{
				return preferred;
			}
			foreach (float lane in TowLanes)
			{
				if (LaneClear(rescue, distance, lane))
				{
					return lane;
				}
			}
			return preferred;
		}

		private bool LaneClear(Rescue rescue, float distance, float lane)
		{
			if (BlocksLane(manager.playerCarController, rescue, distance, lane))
			{
				return false;
			}
			foreach (EnemyController enemy in manager.Enemies)
			{
				if (enemy != null && BlocksLane(enemy.carController, rescue, distance, lane))
				{
					return false;
				}
			}
			return true;
		}

		private bool BlocksLane(CarControllerNew other, Rescue rescue, float distance, float lane)
		{
			if (other == null || other == rescue.Car || IsTowed(other))
			{
				return false;
			}

			Vector3 position = other.transform.position;
			float along = path.Project(position);
			if (Mathf.Abs(along - distance) >= 18f)
			{
				return false;
			}
			var road = path.Sample(along);
			Vector3 offset = position - road.Point;
			float lateral = Vector3.Dot(offset, Vector3.Cross(Vector3.up, road.Forward));
			return Mathf.Abs(offset.y) < 6f && Mathf.Abs(lateral - lane) < 8f;
		}

		private void BeginTow(Rescue rescue)
		{
			Rigidbody body = rescue.Car.rb;
			rescue.HadCollisions = body.detectCollisions;
			rescue.CollisionMode = body.collisionDetectionMode;
			rescue.Interpolation = body.interpolation;
			rescue.Team = reindeer.Launch(transform);
			rescue.WheelSpeed = Vector3.Dot(body.linearVelocity, body.rotation * Vector3.forward);
			body.linearVelocity = Vector3.zero;
			body.angularVelocity = Vector3.zero;
			body.collisionDetectionMode = CollisionDetectionMode.Discrete;
			body.detectCollisions = false;
			body.isKinematic = true;
			body.interpolation = RigidbodyInterpolation.Interpolate;
			if (rescue.Wrecked && rescue.Ally == null && manager.playerCarlink != null)
			{
				manager.playerCarlink.hp = Mathf.Max(1f, manager.playerCarlink.MaxHp);
			}
			Mod.Info("Workshop reindeer are towing " + rescue.Car.name + ".");
		}

		private static void SetPose(Rigidbody body, Vector3 position, Quaternion heading)
		{
			body.MovePosition(position);
			body.MoveRotation(heading);
		}

		private void Release(Rescue rescue, Vector3 velocity)
		{
			Rigidbody body = rescue.Car.rb;
			if (body != null)
			{
				body.isKinematic = false;
				body.interpolation = rescue.Interpolation;
				body.collisionDetectionMode = rescue.CollisionMode;
				body.detectCollisions = rescue.HadCollisions;
				body.linearVelocity = velocity;
				body.angularVelocity = Vector3.zero;
			}
			if (!rescue.Wrecked)
			{
				return;
			}
			rescue.Car.GetComponent<CarDamageVisuals>()?.ClearDamage();
			if (rescue.Ally == null)
			{
				if (manager.playerCarlink != null)
				{
					manager.playerCarlink.hp = Mathf.Max(1f, manager.playerCarlink.MaxHp);
				}
				return;
			}
			EnemyController ally = rescue.Ally;
			EnemyHealth(ally) = EnemyStartingHealth(ally) > 0f ? EnemyStartingHealth(ally) : rescue.Car.carStats.health;
			ally.alive = true;
			ally.ChangeState(new InsideTrackState(ally));
			if (ally.effectsController != null)
			{
				ally.effectsController.StopFireEmission();
				SetEmission(ally.effectsController.smokeEffect, false);
				SetEmission(ally.effectsController.exhaustEffect, true);
			}
		}

		private static void SetEmission(ParticleSystem particles, bool enabled)
		{
			if (particles != null)
			{
				var emission = particles.emission;
				emission.enabled = enabled;
			}
		}

		private IEnumerator FlyAway(ReindeerTeam.Flight team, Vector3 start, Vector3 forward, float stride)
		{
			for (float time = 0f; time < TowRules.DepartureTime; time += Time.deltaTime)
			{
				var (height, rise) = TowRules.DepartureRise(time);
				Vector3 velocity = forward * TowRules.DepartureSpeed + Vector3.up * rise;
				team.SetDeparturePose(start + forward * (TowRules.DepartureSpeed * time) + Vector3.up * height,
					Quaternion.LookRotation(velocity), stride + time);
				yield return null;
			}
			team.Destroy();
			flights.Remove(team);
		}

		private void CancelRescues()
		{
			StopAllCoroutines();
			foreach (Rescue rescue in rescues)
			{
				if (rescue.Team != null)
				{
					if (rescue.Car != null)
					{
						Release(rescue, Vector3.zero);
					}
					rescue.Team.Destroy();
				}
			}
			rescues.Clear();
			foreach (ReindeerTeam.Flight team in flights)
			{
				team.Destroy();
			}
			flights.Clear();
			foreach (var team in remoteTeams.Values)
			{
				team.Destroy();
			}
			remoteTeams.Clear();
			foreach (var previous in remoteTowInterpolation.Values)
			{
				if (previous.Body != null)
				{
					previous.Body.interpolation = previous.Mode;
				}
			}
			remoteTowInterpolation.Clear();
			vehicleSamples.Clear();
		}

		private void OnDisable()
		{
			if (current == this)
			{
				current = null;
			}
			CancelRescues();
		}

		private void OnDestroy() => reindeer?.Dispose();

		// Inspected against Half Grip 0.419. Retain the stock wreck effects and let the HP recovery stop the player's fire.
		private static readonly AccessTools.FieldRef<EnemyController, float> EnemyHealth =
			AccessTools.FieldRefAccess<EnemyController, float>("health");
		private static readonly AccessTools.FieldRef<EnemyController, float> EnemyStartingHealth =
			AccessTools.FieldRefAccess<EnemyController, float>("startingHealthOverride");

		[HarmonyPatch(typeof(TrackManager), "OnPlayerDestroyed")]
		private static class KeepStageRunning
		{
			private static bool Prefix(TrackManager __instance) =>
				current == null || current.manager != __instance || !current.Running ||
				__instance.playerCarController == null || __instance.playerCarController.rb == null;
		}

		[HarmonyPatch(typeof(EnemyController), "DestroyAfterDelay")]
		private static class KeepAllyCar
		{
			private static void Postfix(EnemyController __instance, ref IEnumerator __result)
			{
				WorkshopRescue rescue = current;
				// In a room the Multiplayer mod destroys and replaces wrecked cars itself (stand-ins, and the host's AI by its rule).
				if (rescue != null && rescue.Running && !InRoom && __instance.trackManager == rescue.manager &&
					__instance.carController != null && __instance.carController.rb != null)
				{
					__result = WaitForTow(rescue, __instance, __result);
				}
			}

			private static IEnumerator WaitForTow(WorkshopRescue rescue, EnemyController ally, IEnumerator stock)
			{
				while (rescue != null && rescue.Running && ally != null && !ally.alive)
				{
					yield return null;
				}
				if (ally != null && !ally.alive)
				{
					yield return stock;
				}
			}
		}

		[HarmonyPatch(typeof(CarControllerNew), "FixedUpdate")]
		private static class SuspendDriving
		{
			private static bool Prefix(CarControllerNew __instance) => current == null || !current.IsTowed(__instance);
		}

		// Half Grip 0.419 draws the wheels in UpdateWheelSpin. Supply the free-spin speed for that call only.
		[HarmonyPatch(typeof(CarControllerNew), "UpdateWheelSpin")]
		private static class TowWheelVisuals
		{
			private static void Prefix(CarControllerNew __instance, CarControllerNew.WheelData __0,
				out (bool Active, float Speed, float Grip, float Slip) __state)
			{
				__state = default;
				if (LocalTow(__instance) is not { } rescue)
				{
					return;
				}
				__state = (true, __0.rollingSpeed, __0.currentGripLeft, __0.slipBlend);
				bool driven = __instance.carStats.isAwd || __0.isRearWheel != __instance.carStats.isFwd;
				__0.rollingSpeed = driven ? rescue.WheelSpeed : 0f;
				__0.currentGripLeft = __0.slipBlend = 0f;
			}

			private static void Finalizer(CarControllerNew.WheelData __0, (bool Active, float Speed, float Grip, float Slip) __state)
			{
				if (__state.Active)
				{
					(__0.rollingSpeed, __0.currentGripLeft, __0.slipBlend) = (__state.Speed, __state.Grip, __state.Slip);
				}
			}
		}

		// The stock gauges and in-gear RPM use forwardSpeed, which is not driven by the tires during a tow.
		[HarmonyPatch]
		private static class TowDrivetrainSpeed
		{
			private static IEnumerable<MethodBase> TargetMethods()
			{
				yield return AccessTools.Method(typeof(SpeedDashboard), "Update");
				yield return AccessTools.Method(typeof(CarLink), "UpdateDials");
				yield return AccessTools.Method(typeof(CarLink), "Engine");
				yield return AccessTools.Method(typeof(CarLink), "GetGearing");
				yield return AccessTools.Method(typeof(CarLink), nameof(CarLink.MatchRevs));
				yield return AccessTools.Method(typeof(CarLink), "FixedUpdate");
			}

			private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
			{
				var speed = AccessTools.Field(typeof(CarControllerNew), nameof(CarControllerNew.forwardSpeed));
				var read = AccessTools.Method(typeof(TowDrivetrainSpeed), nameof(ReadSpeed));
				// In 0.419 the first read in CarLink.FixedUpdate feeds StepCvt. Later reads handle driving and automatic controls.
				bool firstOnly = original.DeclaringType == typeof(CarLink) && original.Name == "FixedUpdate";
				bool replaced = false;
				foreach (var instruction in instructions)
				{
					if ((!firstOnly || !replaced) && instruction.LoadsField(speed))
					{
						instruction.opcode = OpCodes.Call;
						instruction.operand = read;
						replaced = true;
					}
					yield return instruction;
				}
			}

			private static float ReadSpeed(CarControllerNew car) => LocalTow(car)?.WheelSpeed ?? car.forwardSpeed;
		}

		[HarmonyPatch(typeof(CarLink), nameof(CarLink.TakeCrashDamage))]
		private static class ShieldTowedPlayer
		{
			private static bool Prefix(CarLink __instance) =>
				current == null || current.manager.playerCarlink != __instance || !current.PlayerInTow;
		}

	}
}
