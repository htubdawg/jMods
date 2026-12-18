using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Holds the trailer's heading at the fifth wheel while the physical joint allows suspension roll and pitch.</summary>
	internal sealed class TruckHitch
	{
		// Fifth wheel, pin stretch correction and raycast tyre grip adapted from htubdawg/HalfGripOpenWorld,
		// OpenWorld/src/TruckBody.cs at 008ce305da0c8991e85a5bee0bd0cc6b51bfc48e.
		// TrafficTrucks.cs at the same commit uses a 1,400 kg reference car for the game's mass scale.
		// Two loaded-van equivalents make the chase trailer harder for a car to knock sideways.
		private const float ReferenceCarKg = 1400f, LoadedTrailerKg = 54000f;
		private const float StockCarMass = 1000f;
		private const float PitchLimit = 0.5f, RoadRoll = 8f, HallRoll = 2f;
		private const float TyreRadius = 0.515f * BossTruck.Scale;
		private const float Travel = 0.65f;
		private const float RayLift = TrailerGuide.GroundProbe;
		private const float Sag = 0.45f, DampingRatio = 0.45f;
		private const float CentreZ = -7f;
		// BossModel.TrailerWheels lists the four dual-tyre pairs in contact order.
		private static readonly Vector3[] Contacts = {
			DualContact(0), DualContact(2), DualContact(4), DualContact(6),
		};
		private static readonly Vector3 Pin = Vector3.up * (1.22f * BossTruck.Scale);
		// Move the hitch back on the tractor deck so the van's front corners clear the cab at high yaw.
		private static readonly Vector3 Deck = BossModel.Kingpin * BossTruck.Scale + Pin - Vector3.forward * (0.8f * BossTruck.Scale);
		private static readonly float TandemWheelbase = -(Contacts[0].z + Contacts[2].z) * 0.5f;
		private readonly Rigidbody tractor, trailer, pivot;
		private readonly int groundMask;
		private readonly float supportedMass;
		private readonly ConfigurableJoint joint;
		private float rollLimit = RoadRoll;
		private Vector3 angles;
		internal bool Simulates { get; }
		internal Vector3 Angles => angles;

		internal TruckHitch(Rigidbody tractor, Rigidbody trailer, int groundLayer, Rigidbody player, bool simulates)
		{
			this.tractor = tractor;
			this.trailer = trailer;
			groundMask = 1 << groundLayer;
			Simulates = simulates;
			if (!simulates)
			{
				return;
			}

			foreach (Collider collider in trailer.GetComponents<Collider>())
			{
				// Wheel and chassis boxes can otherwise grab the floor as the suspension rolls under cornering.
				collider.excludeLayers |= groundMask;
			}

			float carMass = player != null ? player.mass : StockCarMass;
			trailer.mass = carMass * LoadedTrailerKg / ReferenceCarKg;
			trailer.centerOfMass = new Vector3(0f, 2f, CentreZ) * BossTruck.Scale;
			// Model the loaded van's inertia independently of the hollow shell and door colliders.
			Vector3 size = new Vector3(2.6f, 3.2f, 16.2f) * BossTruck.Scale;
			Vector3 squared = Vector3.Scale(size, size);
			trailer.inertiaTensorRotation = Quaternion.identity;
			trailer.inertiaTensor = trailer.mass / 12f * new Vector3(
				squared.y + squared.z, squared.x + squared.z, squared.x + squared.y);
			supportedMass = -trailer.mass * trailer.centerOfMass.z / TandemWheelbase;
			trailer.angularDamping = 0.5f;
			trailer.solverIterations = 16;
			trailer.solverVelocityIterations = 4;
			trailer.maxAngularVelocity = 5f;
			// A collider-free body at the kingpin lets the joint enforce yaw independently of the cab's heading.
			var anchor = new GameObject("Trailer heading anchor");
			anchor.transform.SetParent(tractor.transform.parent, false);
			anchor.transform.SetPositionAndRotation(trailer.position + trailer.rotation * Pin, trailer.rotation);
			pivot = anchor.AddComponent<Rigidbody>();
			pivot.useGravity = false;
			pivot.isKinematic = true;
			joint = trailer.gameObject.AddComponent<ConfigurableJoint>();
			joint.connectedBody = pivot;
			joint.autoConfigureConnectedAnchor = false;
			joint.anchor = Pin;
			joint.connectedAnchor = Vector3.zero;
			joint.axis = Vector3.right;
			joint.secondaryAxis = Vector3.up;
			joint.xMotion = joint.yMotion = joint.zMotion = ConfigurableJointMotion.Locked;
			joint.angularXMotion = joint.angularZMotion = ConfigurableJointMotion.Limited;
			joint.angularYMotion = ConfigurableJointMotion.Locked;
			joint.lowAngularXLimit = new SoftJointLimit { limit = -PitchLimit };
			joint.highAngularXLimit = new SoftJointLimit { limit = PitchLimit };
			joint.angularZLimit = new SoftJointLimit { limit = RoadRoll };
			// Let the joint solve contact and suspension together. Only project the pin after a large separation.
			joint.projectionMode = JointProjectionMode.PositionAndRotation;
			joint.projectionDistance = 0.35f;
			joint.projectionAngle = 180f;
			joint.enableCollision = false;
		}

		internal void IgnoreTractorContacts()
		{
			if (!Simulates)
			{
				return;
			}
			var trailerColliders = trailer.GetComponentsInChildren<Collider>();
			foreach (Collider cab in tractor.GetComponentsInChildren<Collider>())
			{
				foreach (Collider van in trailerColliders)
				{
					Physics.IgnoreCollision(cab, van);
				}
			}
		}

		internal static float RoadYaw(LoopCourse course, float distance, float lane, Vector3 cabPosition, Quaternion cabRotation)
		{
			Vector3 pin = cabPosition + cabRotation * Deck;
			var (axleX, axleZ) = TrailerGuide.RoadAxle(course, distance, pin.x, pin.z, TandemWheelbase, lane);
			Vector3 direction = new Vector3(pin.x - axleX, 0f, pin.z - axleZ);
			return Mathf.Clamp(Vector3.SignedAngle(cabRotation * Vector3.forward, direction, Vector3.up), -TrailerGuide.YawLimit, TrailerGuide.YawLimit);
		}

		internal static Vector3 Origin(Quaternion relative) => Deck - relative * Pin;

		internal static float SwipeYaw(float roadYaw, float offset) =>
			TrailerGuide.SwipeYaw(roadYaw, offset, TandemWheelbase);

		internal void Place(Vector3 cabPosition, Quaternion cabRotation, Vector3 initialAngles, float speed, bool parked)
		{
			angles = initialAngles;
			Quaternion relative = Quaternion.Euler(angles);
			trailer.position = cabPosition + cabRotation * Origin(relative);
			trailer.rotation = cabRotation * relative;
			if (Simulates)
			{
				pivot.position = cabPosition + cabRotation * Deck;
				pivot.rotation = cabRotation * Quaternion.Euler(0f, angles.y, 0f);
			}
			if (Simulates && !parked)
			{
				DriveBody();
				trailer.linearVelocity = trailer.rotation * Vector3.forward * speed;
				trailer.angularVelocity = Vector3.zero;
			}
		}

		/// <summary>Use the same axle trajectory at sprint speed while the trailer's collision body follows the guide.</summary>
		internal void GuideSprint(Vector3 cabPosition, Quaternion cabRotation, float yaw, float dt)
		{
			if (!trailer.isKinematic)
			{
				trailer.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
				trailer.isKinematic = true;
			}
			MovePivot(cabPosition, cabRotation, yaw);
			angles = new Vector3(Mathf.MoveTowards(angles.x, 0f, 150f * dt), yaw, Mathf.MoveTowards(angles.z, 0f, 150f * dt));
			Quaternion relative = Quaternion.Euler(angles);
			trailer.MovePosition(cabPosition + cabRotation * Origin(relative));
			trailer.MoveRotation(cabRotation * relative);
		}

		internal bool Guided => Simulates && trailer.isKinematic;

		internal void Follow(Vector3 cabPosition, Quaternion cabRotation, float yaw, Vector3 remoteAngles, float dt)
		{
			angles = Vector3.Lerp(angles, remoteAngles, 14f * dt);
			angles.y = yaw;
			Quaternion relative = Quaternion.Euler(angles);
			trailer.MovePosition(cabPosition + cabRotation * Origin(relative));
			trailer.MoveRotation(cabRotation * relative);
		}

		internal void Step(float dt, Vector3 cabPosition, Quaternion cabRotation, float yaw, bool nearHall)
		{
			DriveBody();
			float targetRoll = nearHall ? HallRoll : RoadRoll;
			if (rollLimit != targetRoll)
			{
				rollLimit = Mathf.MoveTowards(rollLimit, targetRoll, 18f * dt);
				joint.angularZLimit = new SoftJointLimit { limit = rollLimit };
			}
			// Read suspension tilt from the last solved step, with heading shared by the joint and rendered body.
			Vector3 tilt = (Quaternion.Inverse(pivot.rotation) * trailer.rotation).eulerAngles;
			float lastYaw = Signed((Quaternion.Inverse(tractor.rotation) * pivot.rotation).eulerAngles.y);
			angles = new Vector3(Mathf.Clamp(Signed(tilt.x), -PitchLimit, PitchLimit), lastYaw,
				Mathf.Clamp(Signed(tilt.z), -rollLimit, rollLimit));
			MovePivot(cabPosition, cabRotation, yaw);

			float massPerContact = supportedMass / Contacts.Length;
			float load = massPerContact * Mathf.Max(0f, -Physics.gravity.y);
			float spring = load / Sag;
			float damper = DampingRatio * 2f * Mathf.Sqrt(spring * massPerContact);
			int grounded = 0;
			foreach (Vector3 contact in Contacts)
			{
				if (Support(contact, load, spring, damper))
				{
					grounded++;
				}
			}
			if (grounded > 0)
			{
				// Pitch and roll belong to the suspension. Dampen them without adding to the heading joint's yaw correction.
				Vector3 localSpin = Quaternion.Inverse(pivot.rotation) * trailer.angularVelocity;
				Vector3 settle = new Vector3(
					TrailerGuide.RestoringAcceleration(Signed(tilt.x) * Mathf.Deg2Rad, localSpin.x), 0f,
					TrailerGuide.RestoringAcceleration(Signed(tilt.z) * Mathf.Deg2Rad, localSpin.z));
				trailer.AddTorque(pivot.rotation * settle * (grounded / (float)Contacts.Length), ForceMode.Acceleration);
			}
		}

		private void MovePivot(Vector3 cabPosition, Quaternion cabRotation, float yaw)
		{
			pivot.MovePosition(cabPosition + cabRotation * Deck);
			pivot.MoveRotation(cabRotation * Quaternion.Euler(0f, yaw, 0f));
		}

		private void DriveBody()
		{
			if (trailer.isKinematic)
			{
				trailer.isKinematic = false;
				trailer.useGravity = true;
				trailer.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
			}
		}

		private bool Support(Vector3 contact, float load, float spring, float damper)
		{
			Vector3 top = trailer.position + trailer.rotation * contact + Vector3.up * RayLift;
			if (!Physics.Raycast(top, Vector3.down, out RaycastHit ground, TyreRadius + RayLift + TrailerGuide.GroundProbe, groundMask, QueryTriggerInteraction.Ignore))
			{
				return false;
			}
			Vector3 velocity = trailer.GetPointVelocity(ground.point);
			float sag = Mathf.Clamp(ground.distance - RayLift - TyreRadius, -Travel, Travel);
			float normal = Mathf.Clamp(load - spring * sag - damper * Vector3.Dot(velocity, ground.normal), 0f, 2f * load);
			trailer.AddForceAtPosition(ground.normal * normal, ground.point);
			return true;
		}

		private static Vector3 DualContact(int first) => (BossModel.TrailerWheels[first] + BossModel.TrailerWheels[first + 1]) * (0.5f * BossTruck.Scale);

		private static float Signed(float degrees) => degrees > 180f ? degrees - 360f : degrees;
	}
}
