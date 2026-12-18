using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Poses the tractor, hinged trailer and skinned Yeti along the scripted chase.</summary>
	internal sealed class BossTruck : MonoBehaviour
	{
		internal const float Scale = 3.3f;
		private const float TractorBumper = BossBrain.TractorBumper;
		private static readonly float Rear = BossModel.LeftHinge.z * Scale;
		private static readonly Bounds RearBumper = new Bounds(new Vector3(0f, 2.5f, Rear - 0.25f), new Vector3(8.56f, 4.4f, 2f));

		private readonly List<Object> assets = new List<Object>();
		private readonly List<ShotSurface> rearSurfaces = new List<ShotSurface>(6);
		private ShotSurface baySkin, roofSkin;
		private readonly List<Transform> wheels = new List<Transform>();
		private readonly Dictionary<Collider, float> wheelColliders = new Dictionary<Collider, float>();
		internal Action<Collision> TruckContact;
		private Transform tractor;
		private Transform leftDoor;
		private Transform leftDoorCollision;
		private Transform trailer;
		private Rigidbody tractorBody, trailerBody;
		private TruckHitch hitch;
		// The last two physics-step poses, with the trailer rotation relative to the tractor so the rendered kingpin stays joined.
		private Vector3 fixedFrom, fixedTo, plannedPosition, plannedVelocity;
		private Quaternion fixedFromRotation, fixedToRotation, trailerFrom, trailerTo;
		private bool posed;
		private Bounds cabBounds, trailerBounds;
		private readonly List<TowClearance.Vehicle> wreckBounds = new List<TowClearance.Vehicle>(2);
		internal IReadOnlyList<TowClearance.Vehicle> WreckBounds => wreckBounds;
		private float frontRamOffset;
		private BoxCollider rearBumperCollider;
		private Light brakeLamp, barrelLamp;
		private Transform yeti;
		private Transform[] bones;
		// Owner (2026-12-05): a second Yeti, picked up at the Workshop, rides the trailer roof in the finale and casts the ice magic.
		private Transform roofYeti;
		private Transform[] roofBones;
		private Transform roofCover;
		private ShotSurface roofCoverSurface;
		private Quaternion[] roofDuck;
		private float roofDuckAmount;
		private BossBrain.Throw roofPoseAttack;
		private float roofPoseTime = -1f;
		private bool roofFell;
		private Vector3 roofFallVelocity;
		private float roofFallTime;
		/// <summary>The roof Yeti is aboard (after the Workshop leap, or put there if a machine missed it).</summary>
		internal bool RoofSeated { get; private set; }
		/// <summary>Where the roof Yeti stands: on the trailer roof (4.11 m) a little in from the rear doors, facing back.</summary>
		private static readonly Vector3 RoofStand = new Vector3(0f, 4.11f * Scale, Rear + 14f);
		private Quaternion[] underhand, presentGrab, carryRun;
		private readonly Dictionary<BossBrain.Throw, Quaternion[]> attackClips = new Dictionary<BossBrain.Throw, Quaternion[]>();

		internal Vector3 HitchAngles => hitch.Angles;
		internal Transform Tractor => tractor;
		internal Transform HitFrame => trailer;

		internal static BossTruck Create(Transform course, Shader shader, string folder, int groundLayer, Rigidbody player, bool simulateTrailer)
		{
			GameObject truck = new GameObject("Yeti truck");
			truck.SetActive(false);
			truck.transform.SetParent(course, false);
			BossTruck model = truck.AddComponent<BossTruck>();
			try
			{
				model.Build(shader, folder);
				model.hitch = new TruckHitch(model.tractorBody, model.trailerBody, groundLayer, player, simulateTrailer);
				truck.SetActive(true);
				model.hitch.IgnoreTractorContacts();
				return model;
			}
			catch
			{
				model.ReleaseAssets();
				Object.Destroy(truck);
				throw;
			}
		}

		private void Build(Shader shader, string folder)
		{
			Material[] materials = new Material[BossModel.Palette.Length + 2];
			materials[0] = MakeMaterial(shader, Color.white, LoadTexture(folder, "truck.png"));
			materials[1] = MakeMaterial(shader, Color.white, LoadTexture(folder, "yeti-coat.png"));
			for (int i = 0; i < BossModel.Palette.Length; i++)
			{
				materials[i + 2] = MakeMaterial(shader, BossModel.Palette[i]);
			}

			tractor = Part(transform, "Tractor", BossModel.Tractor, materials);
			trailer = Part(tractor, "Trailer shell", BossModel.Trailer, materials, BossModel.Kingpin, shotSurface: true);
			BuildCollisions();
			cabBounds = LocalBounds(tractorBody);
			trailerBounds = LocalBounds(trailerBody);
			GameObject brake = new GameObject("Truck brake flash");
			brake.transform.SetParent(trailer, false);
			brake.transform.localPosition = new Vector3(0f, 3f, Rear - 1.1f);
			brakeLamp = brake.AddComponent<Light>();
			brakeLamp.type = LightType.Point;
			brakeLamp.color = new Color(1f, 0.12f, 0.035f);
			brakeLamp.range = 13f;
			brakeLamp.intensity = 4f;
			brakeLamp.enabled = false;
			Part(trailer, "Blackout liner", BossModel.Blackout, materials, shotSurface: true);
			Part(trailer, "Standing platform", BossModel.Platform, materials, shotSurface: true);
			leftDoor = Part(trailer, "Left door", BossModel.LeftDoor, materials, BossModel.LeftHinge, shotSurface: true);
			Transform rightDoor = Part(trailer, "Right door", BossModel.RightDoor, materials, BossModel.RightHinge, shotSurface: true);
			leftDoorCollision = DoorCollision(leftDoor);
			DoorCollision(rightDoor);
			foreach (Collider collider in tractorBody.GetComponentsInChildren<Collider>())
			{
				bodyColliders.Add(collider);
			}
			foreach (Collider collider in trailerBody.GetComponentsInChildren<Collider>())
			{
				bodyColliders.Add(collider);
			}
			Contacts tractorContacts = tractorBody.gameObject.AddComponent<Contacts>();
			tractorContacts.Truck = this;
			trailerBody.gameObject.AddComponent<Contacts>().Truck = this;
			BuildYeti(materials);
			BuildRoofCover(shader);

			var wheel = PackedMesh.ReadMesh("Truck wheel", BossModel.Wheel, materials, Scale, assets);
			foreach (Vector3 point in BossModel.TractorWheels)
			{
				wheels.Add(Attach(tractor, "Wheel", wheel.mesh, wheel.materials, point));
			}
			foreach (Vector3 point in BossModel.TrailerWheels)
			{
				wheels.Add(Attach(trailer, "Wheel", wheel.mesh, wheel.materials, point));
			}
			BuildAccessories(shader);
		}

		/// <summary>Adds the generated hot-rod accessories (stacks, horns, plow, trailer bulbs) as flat-coloured meshes.</summary>
		private void BuildAccessories(Shader shader)
		{
			Material[] palette = new Material[TruckAccessories.Palette.Length];
			for (int i = 0; i < palette.Length; i++)
			{
				palette[i] = MakeMaterial(shader, TruckAccessories.Palette[i]);
			}
			Accessory(tractor, "Tractor accessories", TruckAccessories.TractorVertices, TruckAccessories.TractorTriangles, palette);
			Accessory(trailer, "Trailer bulbs", TruckAccessories.TrailerVertices, TruckAccessories.TrailerTriangles, palette);
		}

		private void Accessory(Transform parent, string name, float[] data, int[][] triangles, Material[] palette)
		{
			int count = data.Length / 6;
			Vector3[] vertices = new Vector3[count];
			Vector3[] normals = new Vector3[count];
			for (int i = 0; i < count; i++)
			{
				vertices[i] = new Vector3(data[i * 6], data[i * 6 + 1], data[i * 6 + 2]) * Scale;
				normals[i] = new Vector3(data[i * 6 + 3], data[i * 6 + 4], data[i * 6 + 5]);
			}
			Mesh mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
			assets.Add(mesh);
			mesh.vertices = vertices;
			mesh.normals = normals;
			List<Material> used = new List<Material>();
			int sub = 0;
			mesh.subMeshCount = triangles.Length;
			for (int i = 0; i < triangles.Length; i++)
			{
				if (triangles[i].Length == 0)
				{
					continue;
				}
				mesh.SetTriangles(triangles[i], sub++, false);
				used.Add(palette[i]);
			}
			mesh.subMeshCount = sub;
			mesh.RecalculateBounds();
			mesh.UploadMeshData(true);
			Attach(parent, name, mesh, used.ToArray(), Vector3.zero);
		}

		private void BuildCollisions()
		{
			tractorBody = CollisionBody("Tractor collisions");
			trailerBody = CollisionBody("Trailer collisions");
			// The box van and its low chassis have different profiles. Leave the rear bay open for shots.
			Box(tractorBody, new Vector3(-1.23f, 0.33f, -1.47f) * Scale, new Vector3(1.23f * Scale, 1.14f * Scale, TractorBumper));
			Box(tractorBody, new Vector3(-1.23f, 1.14f, 1.15f) * Scale, new Vector3(1.23f, 2.95f, 3.7f) * Scale);
			Box(tractorBody, new Vector3(-1.10f, 2.95f, 1.28f) * Scale, new Vector3(1.10f, 3.92f, 2.65f) * Scale);
			Box(tractorBody, new Vector3(-1.23f, 1.14f, 3.85f) * Scale, new Vector3(1.23f, 1.93f, 5.56f) * Scale);
			// The plow blade from TruckAccessories, so a car meets steel rather than passing through it.
			Box(tractorBody, new Vector3(-1.45f, 0.28f, 5.56f) * Scale, new Vector3(1.45f, 1.26f, 6.45f) * Scale);
			float front = 0.91f * Scale;
			float halfWidth = 1.295f * Scale;
			Box(trailerBody, new Vector3(-halfWidth, 1.10f * Scale, Rear), new Vector3(halfWidth, 1.36f * Scale, front));
			Box(trailerBody, new Vector3(-halfWidth, 1.36f * Scale, Rear), new Vector3(-3.9f, 4.11f * Scale, front));
			Box(trailerBody, new Vector3(3.9f, 1.36f * Scale, Rear), new Vector3(halfWidth, 4.11f * Scale, front));
			Box(trailerBody, new Vector3(-3.9f, 3.98f * Scale, Rear), new Vector3(3.9f, 4.11f * Scale, front));
			Box(trailerBody, new Vector3(-3.9f, 1.36f * Scale, front - 0.4f), new Vector3(3.9f, 3.98f * Scale, front));
			Box(trailerBody, new Vector3(-0.9f, 0.16f, -14.25f) * Scale, new Vector3(0.9f, 1.10f, -11.8f) * Scale);
			// A solid rear bumper also provides the contact surface for player plow hits.
			rearBumperCollider = Box(trailerBody, new Vector3(-halfWidth, 0.45f * Scale, Rear - 0.55f),
				new Vector3(halfWidth, 1.10f * Scale, Rear + 0.35f));
			AddWheelColliders(tractorBody, BossModel.TractorWheels, true);
			AddWheelColliders(trailerBody, BossModel.TrailerWheels, false);
		}

		/// <summary>Give the outer tyres their own contact surfaces so a shell scrape cannot score as a wheel ram.</summary>
		private void AddWheelColliders(Rigidbody body, Vector3[] points, bool cab)
		{
			foreach (Vector3 point in points)
			{
				if (Mathf.Abs(point.x) < 1f)
				{
					continue;
				}
				BoxCollider wheel = body.gameObject.AddComponent<BoxCollider>();
				wheel.center = (point + Vector3.up * 0.025f) * Scale;
				wheel.size = new Vector3(0.42f, 0.86f, 0.96f) * Scale;
				float alongRig = cab ? point.z : point.z + BossModel.Kingpin.z;
				wheelColliders.Add(wheel, Mathf.Lerp(1f, 1.15f, Mathf.InverseLerp(-13.6f, 4.6f, alongRig)));
			}
		}

		private Rigidbody CollisionBody(string name)
		{
			GameObject body = new GameObject(name);
			body.transform.SetParent(transform, false);
			Rigidbody rigidbody = body.AddComponent<Rigidbody>();
			rigidbody.isKinematic = true;
			rigidbody.useGravity = false;
			rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
			return rigidbody;
		}

		private static BoxCollider Box(Rigidbody body, Vector3 min, Vector3 max)
		{
			BoxCollider box = body.gameObject.AddComponent<BoxCollider>();
			box.center = (min + max) * 0.5f;
			box.size = max - min;
			return box;
		}

		private Transform DoorCollision(Transform door)
		{
			GameObject proxy = new GameObject(door.name + " collision");
			proxy.transform.SetParent(trailerBody.transform, false);
			proxy.transform.localPosition = door.localPosition;
			Bounds bounds = door.GetComponent<MeshFilter>().sharedMesh.bounds;
			BoxCollider box = proxy.AddComponent<BoxCollider>();
			box.center = bounds.center;
			box.size = bounds.size;
			return proxy.transform;
		}

		private static Bounds LocalBounds(Rigidbody body)
		{
			Bounds extent = default;
			foreach (BoxCollider box in body.GetComponents<BoxCollider>())
			{
				extent.Encapsulate(box.center - box.size * 0.5f);
				extent.Encapsulate(box.center + box.size * 0.5f);
			}
			return extent;
		}

		private static void PlaceBody(Rigidbody body, Vector3 position, Quaternion rotation, bool reset)
		{
			if (reset)
			{
				body.position = position;
				body.rotation = rotation;
				return;
			}
			body.MovePosition(position);
			body.MoveRotation(rotation);
		}

		/// <summary>A skinned Yeti on the trailer at <paramref name="stand"/>, facing out of the rear, and its bones.</summary>
		private Transform MakeRig(string name, Vector3 stand, Material[] materials, out Transform[] rigBones, out ShotSurface hitSkin)
		{
			Transform root = new GameObject(name).transform;
			root.SetParent(trailer, false);
			root.localPosition = stand;
			root.localRotation = Quaternion.Euler(0f, 180f, 0f);

			rigBones = new Transform[BossModel.Bones.Length];
			Matrix4x4[] bindposes = new Matrix4x4[rigBones.Length];
			for (int i = 0; i < rigBones.Length; i++)
			{
				var joint = BossModel.Bones[i];
				Transform bone = new GameObject(joint.Name).transform;
				bone.SetParent(joint.Parent < 0 ? root : rigBones[joint.Parent], false);
				bone.localPosition = joint.Position * Scale;
				bone.localRotation = joint.Rotation;
				rigBones[i] = bone;
				bindposes[i] = bone.worldToLocalMatrix * root.localToWorldMatrix;
			}

			var body = PackedMesh.ReadMesh(name + " skin", BossModel.Yeti, materials, Scale, assets, bindposes, keepReadable: true);
			SkinnedMeshRenderer skin = root.gameObject.AddComponent<SkinnedMeshRenderer>();
			skin.sharedMesh = body.mesh;
			skin.sharedMaterials = body.materials;
			skin.bones = rigBones;
			skin.quality = SkinQuality.Bone4;
			// Bounds are in the renderer's local space, including the arm at full stretch.
			skin.localBounds = new Bounds(new Vector3(0f, 4.1f, 0f), new Vector3(11f, 9.5f, 8f));
			hitSkin = new ShotSurface(root, body.mesh, assets, skin);
			return root;
		}

		private void BuildYeti(Material[] materials)
		{
			yeti = MakeRig("Yeti", BossModel.YetiStand * Scale, materials, out bones, out baySkin);
			roofYeti = MakeRig("Roof Yeti", RoofStand, materials, out roofBones, out roofSkin);
			roofYeti.gameObject.SetActive(false);
			underhand = ReadClip(BossModel.Underhand, BossBrain.UnderhandDuration);
			roofDuck = BuildRoofDuck();
			attackClips.Add(BossBrain.Throw.AmmoRoll, ReadClip(BossModel.AmmoRoll, BossBrain.UnderhandDuration));
			attackClips.Add(BossBrain.Throw.Explosive, ReadClip(BossModel.Explosive, BossBrain.UnderhandDuration));
			attackClips.Add(BossBrain.Throw.IceBarrel, ReadClip(BossModel.Sap, BossBrain.UnderhandDuration));
			attackClips.Add(BossBrain.Throw.Snow, ReadClip(BossModel.Snow, BossBrain.UnderhandDuration));
			attackClips.Add(BossBrain.Throw.Ice, ReadClip(BossModel.Ice, BossBrain.UnderhandDuration));
			presentGrab = ReadClip(BossModel.PresentGrab, WorkshopStageLayout.GrabDuration);
			carryRun = ReadClip(BossModel.CarryRun, WorkshopStageLayout.RunCycle);
			barrelLamp = new GameObject("Yeti barrel glow").AddComponent<Light>();
			barrelLamp.transform.SetParent(bones[BossModel.Hand], false);
			barrelLamp.transform.localPosition = new Vector3(0f, 0.54f, 0f);
			barrelLamp.type = LightType.Point;
			barrelLamp.range = 9f;
			barrelLamp.enabled = false;
			PoseYeti(BossBrain.Throw.None, 0f);
		}

		private void BuildRoofCover(Shader shader)
		{
			Vector3 size = new Vector3(8.2f, 4.15f, 1.35f);
			Mesh ice = RoofMagic.IceBlock(size);
			assets.Add(ice);
			var material = MakeMaterial(shader, new Color(0.50f, 0.78f, 0.91f));
			roofCover = Attach(trailer, "Roof Yeti ice barrier", ice, new[] { material },
				(RoofStand + Vector3.back * 3.65f) / Scale);
			roofCover.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			roofCoverSurface = new ShotSurface(roofCover, ice, assets);
			roofCover.gameObject.SetActive(false);
		}

		private Quaternion[] BuildRoofDuck()
		{
			// Angle each joint around the rig's rest X axis. Lowering the pelvis keeps the bent legs on the roof.
			float[] bends = { 0f, 68f, 42f, 0f, 0f, -20f, 0f, 0f, -20f, 0f, -65f, 119f, -54f, -65f, 119f, -54f };
			var rest = new Quaternion[roofBones.Length];
			var duck = new Quaternion[roofBones.Length];
			for (int i = 0; i < roofBones.Length; i++)
			{
				var joint = BossModel.Bones[i];
				Quaternion parent = joint.Parent < 0 ? Quaternion.identity : rest[joint.Parent];
				rest[i] = parent * joint.Rotation;
				duck[i] = Quaternion.Inverse(parent) * Quaternion.AngleAxis(bends[i], Vector3.right) * parent * underhand[i];
			}
			return duck;
		}

		private Quaternion[] ReadClip(string data, float duration)
		{
			using BinaryReader reader = PackedMesh.Open(data);
			int frames = reader.ReadUInt16();
			if (frames != Mathf.RoundToInt(duration * 24f) + 1)
			{
				throw new InvalidDataException("The exported throw clip does not match the chase timing.");
			}
			Quaternion[] keys = new Quaternion[bones.Length * frames];
			for (int i = 0; i < keys.Length; i++)
			{
				keys[i] = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
			}
			return keys;
		}

		internal void Pose(ChasePath path, BossBrain brain, float targetLane = 0f, float dt = 0f,
			bool initial = false, bool? ramming = null, Vector3 remoteHitch = default, float cutoffSweep = 0f)
		{
			ToStep();
			bool frontRam = ramming ?? brain.FrontRamActive;
			float ramLane = frontRam ? Mathf.Clamp(targetLane, -BarrelRules.LaneWidth, BarrelRules.LaneWidth) : 0f;
			frontRamOffset = Mathf.MoveTowards(frontRamOffset, ramLane, 18f * dt);
			bool swiping = brain.Attack == BossBrain.Throw.Cutoff;
			var (cabSteer, trailerSteer) = swiping ? BossBrain.CutoffSteering(brain.AttackTime, cutoffSweep) : default;
			var front = path.Sample(brain.Distance, frontRamOffset + cabSteer);
			// The cab changes lanes at road speed and takes the fifth wheel with it.
			Vector3 roadAxis = path.Sample(brain.Distance + 9f).Point - path.Sample(brain.Distance - 9f).Point;
			Vector3 travel = front.Point - plannedPosition;
			Vector3 axis = posed && dt > 0f && travel.sqrMagnitude is > 0.01f and < 100f
				? Vector3.Slerp(roadAxis.normalized, travel.normalized, 0.7f) : roadAxis;
			Quaternion heading = Quaternion.LookRotation(axis.sqrMagnitude > 0.01f ? axis : front.Forward);
			bool jumped = !posed || initial || !gameObject.activeSelf || (front.Point - fixedTo).sqrMagnitude > 40f * 40f;
			plannedVelocity = !jumped && dt > 0f ? (front.Point - plannedPosition) / dt : Vector3.zero;
			plannedPosition = front.Point;

			float yaw = TruckHitch.RoadYaw(path.Course, brain.Distance, frontRamOffset + cabSteer, front.Point, heading);
			if (swiping)
			{
				yaw = TruckHitch.SwipeYaw(yaw, trailerSteer);
			}
			bool guided = hitch.Simulates && (brain.Phase is BossBrain.State.Sprinting or BossBrain.State.Regrouping);
			if (guided && !jumped)
			{
				hitch.GuideSprint(front.Point, heading, yaw, dt);
			}
			else if (jumped || hitch.Guided)
			{
				PlaceBody(tractorBody, front.Point, heading, reset: true);
				Vector3 angles = hitch.Simulates ? hitch.Angles : remoteHitch;
				angles.y = yaw;
				hitch.Place(front.Point, heading, angles, brain.Speed, parked: initial || guided);
			}
			else if (hitch.Simulates)
			{
				var (leg, local) = path.Course.Locate(brain.Distance);
				float hallOffset = local - WorkshopStageLayout.Local;
				bool nearHall = leg == WorkshopStageLayout.Leg && hallOffset >= WorkshopStageLayout.Entrance - 90f &&
					hallOffset <= WorkshopStageLayout.Exit + 65f;
				hitch.Step(dt, front.Point, heading, yaw, nearHall);
			}
			else
			{
				hitch.Follow(front.Point, heading, yaw, remoteHitch, dt);
			}
			Vector3 cabPosition = hitch.Simulates && !guided ? tractorBody.position : front.Point;
			Quaternion cabRotation = hitch.Simulates && !guided ? tractorBody.rotation : heading;
			Quaternion relative = Quaternion.Euler(hitch.Angles);
			fixedFrom = jumped ? cabPosition : fixedTo;
			fixedFromRotation = jumped ? cabRotation : fixedToRotation;
			trailerFrom = jumped ? relative : trailerTo;
			fixedTo = cabPosition;
			fixedToRotation = cabRotation;
			trailerTo = relative;
			posed = true;
			ToStep();
			if (!jumped)
			{
				PlaceBody(tractorBody, front.Point, heading, reset: false);
			}
			leftDoor.localRotation = Quaternion.Euler(0f, BossModel.LeftAngle * brain.Door, 0f);
			leftDoorCollision.localRotation = leftDoor.localRotation;
			float wheelAngle = brain.Distance / (0.515f * Scale) * Mathf.Rad2Deg;
			foreach (Transform wheel in wheels)
			{
				wheel.localRotation = Quaternion.Euler(wheelAngle, 0f, 0f);
			}
			bool flashBrakes = (int)(brain.AttackTime * 9f) % 2 == 0;
			brakeLamp.enabled = brain.Attack == BossBrain.Throw.BrakeCheck
				? BossBrain.Braking(brain.AttackTime) || (brain.AttackTime < BossBrain.BrakeRelease && flashBrakes)
				: brain.Attack == BossBrain.Throw.Cutoff && brain.AttackTime < BossBrain.CutoffRelease && flashBrakes;
			PoseYeti(BossBrain.IsRoofAttack(brain.Attack) ? BossBrain.Throw.None : brain.Attack, brain.AttackTime);
			PoseRoofYeti(brain, dt);
			barrelLamp.enabled = (brain.Attack is BossBrain.Throw.Explosive or BossBrain.Throw.IceBarrel) &&
				brain.AttackTime < BossBrain.UnderhandRelease;
			if (barrelLamp.enabled)
			{
				barrelLamp.color = brain.Attack == BossBrain.Throw.Explosive
					? new Color(1f, 0.12f, 0.04f) : ChaseBarrel.IceBlue;
				float bright = Mathf.Clamp01(brain.AttackTime / 0.28f);
				barrelLamp.intensity = bright * (4f + Mathf.PingPong(brain.AttackTime * 13f, 2f));
			}
		}

		/// <summary>
		/// Owner (2026-12-05): the truck was jittery. It is moved in the physics step (50 a second) while the camera rides the player's
		/// car every frame. Each frame the rig is drawn where the player's car is drawn: between the last two steps when the car's body
		/// interpolates (one step behind, as Unity draws it), ahead of the last step when it extrapolates, at the step without either.
		/// The collision bodies stay on the steps.
		/// </summary>
		/// <summary>Back to the last physics step's exact pose, for the step's own reads: between steps the rig is drawn where the frame's time puts it.</summary>
		internal void ToStep()
		{
			if (posed)
			{
				tractor.SetPositionAndRotation(fixedTo, fixedToRotation);
				trailer.SetLocalPositionAndRotation(TruckHitch.Origin(trailerTo), trailerTo);
			}
		}

		internal void Render(RigidbodyInterpolation mode)
		{
			if (!posed || mode == RigidbodyInterpolation.None)
			{
				return;
			}
			float step = Mathf.Max(0.001f, Time.fixedDeltaTime);
			float alpha = Mathf.Clamp01((Time.time - Time.fixedTime) / step);
			if (mode == RigidbodyInterpolation.Extrapolate)
			{
				alpha += 1f;
			}
			tractor.SetPositionAndRotation(Vector3.LerpUnclamped(fixedFrom, fixedTo, alpha), Quaternion.SlerpUnclamped(fixedFromRotation, fixedToRotation, alpha));
			Quaternion relative = Quaternion.Slerp(trailerFrom, trailerTo, alpha);
			trailer.SetLocalPositionAndRotation(TruckHitch.Origin(relative), relative);
		}

		internal TruckWreck CaptureWreck()
		{
			Vector3 at = tractorBody.position;
			return new TruckWreck(at.x, at.y, at.z, tractorBody.rotation.eulerAngles.y, plannedVelocity.x, plannedVelocity.z);
		}

		internal void PoseWreck(TruckWreck wreck, float age, Vector3 hitchAngles)
		{
			if (wreckBounds.Count != 0)
			{
				return;
			}
			Vector3 start = new Vector3(wreck.X, wreck.Y, wreck.Z);
			Vector3 velocity = new Vector3(wreck.VelocityX, 0f, wreck.VelocityZ);
			Quaternion heading = Quaternion.Euler(0f, wreck.Yaw, 0f);
			float rollSide = Vector3.Dot(velocity, heading * Vector3.right) < 0f ? 1f : -1f;
			float roll = Mathf.SmoothStep(0f, 94f, age / 0.95f);
			Vector3 at = start + velocity * TruckFinaleRules.WreckTravel(age);
			// Keep the lower outside edge above the road as the rig settles onto its side.
			at.y += 4.8f * Mathf.Sin(roll * Mathf.Deg2Rad);
			Quaternion rotation = heading * Quaternion.Euler(0f, Mathf.SmoothStep(0f, 24f, age / 2f) * -rollSide, roll * rollSide);
			Quaternion relative = Quaternion.Euler(hitchAngles);
			fixedFrom = posed ? fixedTo : at;
			fixedFromRotation = posed ? fixedToRotation : rotation;
			trailerFrom = posed ? trailerTo : relative;
			fixedTo = at;
			fixedToRotation = rotation;
			trailerTo = relative;
			posed = true;
			if (!trailerBody.isKinematic)
			{
				trailerBody.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
				trailerBody.isKinematic = true;
			}
			Vector3 trailerAt = at + rotation * TruckHitch.Origin(relative);
			Quaternion trailerRotation = rotation * relative;
			bool settled = age >= TruckFinaleRules.WreckSlideTime;
			PlaceBody(tractorBody, at, rotation, reset: settled);
			PlaceBody(trailerBody, trailerAt, trailerRotation, reset: settled);
			if (settled)
			{
				fixedFrom = fixedTo;
				fixedFromRotation = fixedToRotation;
				trailerFrom = trailerTo;
				wreckBounds.Add(WreckBox(cabBounds, at, rotation));
				wreckBounds.Add(WreckBox(trailerBounds, trailerAt, trailerRotation));
			}
			brakeLamp.enabled = barrelLamp.enabled = false;
			ToStep();
		}

		private static TowClearance.Vehicle WreckBox(Bounds bounds, Vector3 at, Quaternion rotation)
		{
			Vector3 forward = rotation * Vector3.forward;
			var body = new TowClearance.Box(at + rotation * bounds.center,
				rotation * Vector3.right * bounds.extents.x, rotation * Vector3.up * bounds.extents.y, forward * bounds.extents.z);
			return new TowClearance.Vehicle(body, forward, Vector3.zero);
		}

		private void PoseYeti(BossBrain.Throw attack, float time)
		{
			bool animated = attackClips.TryGetValue(attack, out Quaternion[] keys);
			keys ??= underhand;
			ApplyClip(keys, animated || attack == BossBrain.Throw.Underhand ? time : 0f);
			baySkin.InvalidatePose();
		}

		/// <summary>The Workshop's Yeti (the second one, who boards the roof): on the hall floor, grabbing or running with the present.</summary>
		internal void PoseWorkshopYeti(Transform floor, Vector3 position, Quaternion rotation, float grabTime, float runTime)
		{
			if (RoofSeated || roofFell)
			{
				return;
			}
			roofYeti.gameObject.SetActive(true);
			if (roofYeti.parent != floor)
			{
				roofYeti.SetParent(floor, false);
			}
			roofYeti.SetLocalPositionAndRotation(position, rotation);
			if (runTime > 0f)
			{
				ApplyClip(roofBones, carryRun, Mathf.Repeat(runTime * 1.42f, WorkshopStageLayout.RunCycle));
			}
			else
			{
				ApplyClip(roofBones, presentGrab, grabTime);
			}
		}

		/// <summary>
		/// The Workshop leap: from the take-off beside the hall (world) in an arc onto the trailer roof, which moves with the crawling
		/// truck, turning to face back over the rear as he lands (<paramref name="s"/> 0 to 1). Owner (2026-12-05): the truck picks up
		/// the Workshop's Yeti, who jumps onto the roof (the Yeti in the trailer stays in the bay).
		/// </summary>
		internal void LeapYeti(Vector3 takeOff, Quaternion takeOffRotation, float s, float runTime)
		{
			if (RoofSeated || roofFell)
			{
				return;
			}
			roofYeti.gameObject.SetActive(true);
			if (roofYeti.parent != trailer)
			{
				roofYeti.SetParent(trailer, true);
			}
			Vector3 roof = trailer.TransformPoint(RoofStand);
			Quaternion stand = trailer.rotation * Quaternion.Euler(0f, 180f, 0f);
			float arc = 4f * s * (1f - s) * LeapHeight;
			roofYeti.SetPositionAndRotation(Vector3.Lerp(takeOff, roof, s) + Vector3.up * arc,
				Quaternion.Slerp(takeOffRotation, stand, Mathf.SmoothStep(0f, 1f, s)));
			ApplyClip(roofBones, carryRun, Mathf.Repeat(runTime * 1.42f, WorkshopStageLayout.RunCycle));
		}

		/// <summary>How high the Workshop leap rises above the straight line from take-off to the bay (units).</summary>
		private const float LeapHeight = 10f;

		internal Quaternion YetiRotation => yeti.rotation;

		internal Vector3 RightGrip => bones[BossModel.Hand].TransformPoint(new Vector3(0f, 0.54f, 0f));

		/// <summary>The Workshop Yeti's hand and facing, for the present he carries.</summary>
		internal Transform RoofHand => roofBones[BossModel.Hand];
		internal Vector3 RoofGrip => RoofHand.TransformPoint(new Vector3(0f, 0.54f, 0f));
		internal Transform RoofCoverAnchor => roofCover;
		internal Vector3 RoofCoverCenter => roofCover.TransformPoint(new Vector3(0f, 2.1f, 0f));
		internal Quaternion RoofRotation => roofYeti.rotation;

		/// <summary>The Workshop Yeti put away again (after the hall's set-up measured his grip).</summary>
		internal void HideRoofYeti()
		{
			roofYeti.SetParent(trailer, false);
			roofYeti.SetLocalPositionAndRotation(RoofStand, Quaternion.Euler(0f, 180f, 0f));
			roofYeti.gameObject.SetActive(false);
		}

		/// <summary>The roof Yeti stands on the roof from here on (after the leap; at once on a machine that missed it).</summary>
		internal void SeatRoofYeti()
		{
			if (roofFell)
			{
				return;
			}
			roofYeti.gameObject.SetActive(true);
			roofYeti.SetParent(trailer, false);
			roofYeti.SetLocalPositionAndRotation(RoofStand, Quaternion.Euler(0f, 180f, 0f));
			ApplyClip(roofBones, underhand, 0f);
			roofBones[0].localPosition = BossModel.Bones[0].Position * Scale;
			roofSkin.InvalidatePose();
			roofPoseTime = -1f;
			RoofSeated = true;
		}

		/// <summary>The defeated Yeti keeps the truck's forward momentum as he tumbles away from the roof.</summary>
		internal void FallRoofYeti(float speed, float dt)
		{
			if (!roofFell)
			{
				SeatRoofYeti();
				roofFell = true;
				RoofSeated = false;
				roofYeti.SetParent(transform, true);
				roofFallVelocity = tractor.forward * speed + tractor.right * 11f + Vector3.up * 3f;
			}
			if (!roofYeti.gameObject.activeSelf)
			{
				return;
			}

			roofFallTime += dt;
			roofFallVelocity += Vector3.down * 32f * dt;
			roofYeti.position += roofFallVelocity * dt;
			roofYeti.Rotate(new Vector3(160f, 90f, -220f) * dt, Space.Self);
			if (roofYeti.position.y < 0.45f || roofFallTime >= 1.5f)
			{
				roofYeti.gameObject.SetActive(false);
			}
		}

		/// <summary>The roof Yeti's pose: the chest-beat for a frost bolt, the ground-pound for an ice wall, otherwise his stance.</summary>
		private void PoseRoofYeti(BossBrain brain, float dt)
		{
			bool cover = RoofSeated && brain.RoofCover;
			if (roofCover.gameObject.activeSelf != cover)
			{
				roofCover.gameObject.SetActive(cover);
			}
			if (!RoofSeated)
			{
				return;
			}
			BossBrain.Throw attack = brain.Attack;
			bool formingCover = brain.FormingRoofCover;
			if (formingCover) attack = BossBrain.Throw.Explosive; // Reuse the two-handed overhead lift.
			bool casting = formingCover || BossBrain.IsRoofAttack(attack);
			if (!casting) attack = BossBrain.Throw.None;
			float time = formingCover ? brain.RoofCoverAge : casting ? brain.AttackTime : 0f;
			float duck = Mathf.MoveTowards(roofDuckAmount, cover && !casting ? 1f : 0f, dt * 5f);
			// Bone transforms are local to the rig. Road movement alone does not invalidate the baked shot mesh.
			if (roofPoseAttack == attack && roofPoseTime == time && roofDuckAmount == duck)
			{
				return;
			}
			roofPoseAttack = attack;
			roofPoseTime = time;
			roofDuckAmount = duck;
			Quaternion[] keys = attack switch
			{
				BossBrain.Throw.Explosive => attackClips[BossBrain.Throw.Explosive],
				BossBrain.Throw.FrostBolt => attackClips[BossBrain.Throw.Snow],
				BossBrain.Throw.IceWall => attackClips[BossBrain.Throw.Ice],
				_ => underhand,
			};
			ApplyClip(roofBones, keys, time);
			if (cover || roofDuckAmount > 0f)
			{
				for (int i = 0; i < roofBones.Length; i++)
				{
					roofBones[i].localRotation = Quaternion.Slerp(roofBones[i].localRotation, roofDuck[i], roofDuckAmount);
				}
			}
			// The rig faces backwards. Shift its hips away from the barrier as the torso leans towards it.
			roofBones[0].localPosition = BossModel.Bones[0].Position * Scale + new Vector3(0f, -1.57f, -2.05f) * roofDuckAmount;
			roofSkin.InvalidatePose();
		}

		internal Vector3 RoofAimPoint => roofBones[BossModel.Chest].TransformPoint(new Vector3(0f, 0.7f, 0f));
		internal Vector3 RoofHeadAimPoint => roofBones[BossModel.Head].TransformPoint(new Vector3(0f, 0.85f, 0.12f));
		internal Vector3 RoofMouth => roofBones[BossModel.Head].position + Vector3.up * 0.35f - trailer.forward * 1.05f;
		internal Vector3 RoofDeck => roofYeti.position;

		/// <summary>A shot along <paramref name="ray"/> (within <paramref name="reach"/>) at the roof Yeti: where it hits him.</summary>
		internal bool ShotRoof(Ray ray, float reach, out Vector3 point)
		{
			point = default;
			if (!RoofSeated)
			{
				return false;
			}
			RoofCoverHit(ray, ref reach);
			if (!roofSkin.Hit(ray, ref reach))
			{
				return false;
			}
			point = ray.GetPoint(reach);
			return true;
		}

		private bool RoofCoverHit(Ray ray, ref float reach) => roofCover.gameObject.activeSelf && roofCoverSurface.Hit(ray, ref reach);

		/// <summary>Reject a blast if the barrier lies between its origin and the Yeti.</summary>
		internal float RoofBlastReach(Vector3 at)
		{
			Vector3 offset = RoofAimPoint - at;
			float reach = offset.magnitude;
			return !RoofSeated || RoofCoverHit(new Ray(at, offset.normalized), ref reach) ? -1f : Mathf.Max(0f, reach - 1.8f);
		}

		/// <summary>A rocket's step passing within reach of the roof Yeti: the point it meets him.</summary>
		internal bool RoofCrossing(Vector3 from, Vector3 to, out Vector3 point)
		{
			point = default;
			if (!RoofSeated)
			{
				return false;
			}
			Vector3 aim = RoofAimPoint, span = to - from;
			float reach = span.magnitude;
			if (reach > 0f && RoofCoverHit(new Ray(from, span / reach), ref reach))
			{
				point = from + span.normalized * Mathf.Max(0f, reach - 0.01f);
				return true;
			}
			float t = span.sqrMagnitude > 1e-4f ? Mathf.Clamp01(Vector3.Dot(aim - from, span) / span.sqrMagnitude) : 0f;
			point = from + span * t;
			return (point - aim).sqrMagnitude <= 3.2f * 3.2f;
		}

		private void ApplyClip(Quaternion[] keys, float time) => ApplyClip(bones, keys, time);

		private static void ApplyClip(Transform[] rig, Quaternion[] keys, float time)
		{
			float frame = Mathf.Min(24f * time, keys.Length / rig.Length - 1);
			int first = (int)frame;
			int next = Mathf.Min(first + 1, keys.Length / rig.Length - 1);
			for (int i = 0; i < rig.Length; i++)
			{
				rig[i].localRotation = Quaternion.Slerp(keys[first * rig.Length + i], keys[next * rig.Length + i], frame - first);
			}
		}

		internal Vector3 ReleasePoint(bool ajar = false)
		{
			// Start the barrel just outside the rear plane. Move with the articulated trailer's opening; through the crack by the
			// leaf's free edge when the doors are only ajar (the two-Yeti phase).
			Vector3 hand = trailer.InverseTransformPoint(RightGrip);
			float x = ajar ? Mathf.Clamp(hand.x, -1.1f, -0.6f) : Mathf.Clamp(hand.x, -2.5f, -1.5f);
			return trailer.TransformPoint(x, Mathf.Clamp(hand.y, 6.6f, 11.7f), Rear - 2.65f);
		}

		internal Vector3 FrostBreath => bones[BossModel.Head].position + Vector3.up * 0.35f - trailer.forward * 1.05f;

		internal Vector3 IcePound => trailer.TransformPoint(-1.4f, 4.65f, Rear + 0.3f);

		internal Vector3 Rearward => -trailer.forward;

		internal Vector3 RearPoint => trailer.TransformPoint(0f, 0f, Rear);
		internal Vector3 RearForward => trailer.forward;
		internal Vector3 TruckAimPoint => trailer.TransformPoint(0f, 6f, Rear);
		internal bool OwnsBody(Rigidbody body) => body != null && (body == tractorBody || body == trailerBody);

		/// <summary>Reserve the enclosed volume as well as the shell so a reset cannot spawn inside the hollow trailer.</summary>
		internal bool BlocksReset(TowClearance.Box car)
		{
			if (!gameObject.activeInHierarchy) return false;
			var cab = WreckBox(cabBounds, tractorBody.position, tractorBody.rotation);
			var trailer = WreckBox(trailerBounds, trailerBody.position, trailerBody.rotation);
			return cab.CoversReset(car, 1f) || trailer.CoversReset(car, 5f); // Allow for the open trailer door.
		}
		internal bool IsTrailerProxy(Collider collider) => collider.attachedRigidbody == trailerBody && !wheelColliders.ContainsKey(collider);

		internal Vector3 AimPoint => bones[BossModel.Chest].TransformPoint(new Vector3(0f, 0.7f, 0f));
		internal float BrakeCheckScore(Vector3 position, float closing)
		{
			Vector3 relative = Quaternion.Inverse(trailerBody.rotation) * (position - trailerBody.position);
			return Mathf.Abs(relative.y) <= 4.5f
				? BossBrain.BrakeCheckScore(Rear - relative.z, relative.x, closing)
				: float.PositiveInfinity;
		}

		internal bool ShotTruck(Ray ray, float reach, out Vector3 point, out Vector3 normal)
		{
			point = normal = default;
			bool struck = false;
			float nearest = reach + 0.06f;
			foreach (Collider collider in bodyColliders)
			{
				if (collider.enabled && !collider.isTrigger && collider.Raycast(ray, out RaycastHit hit, nearest))
				{
					struck = true;
					nearest = hit.distance;
					point = hit.point;
					normal = hit.normal;
				}
			}
			return struck;
		}

		internal float TruckBlastReach(Vector3 at)
		{
			float nearest = float.PositiveInfinity;
			foreach (Collider collider in bodyColliders)
			{
				if (collider.enabled && !collider.isTrigger)
				{
					nearest = Mathf.Min(nearest, Vector3.Distance(at, collider.ClosestPoint(at)));
				}
			}
			return nearest;
		}

		internal float RearPlowDamage(CarControllerNew player, Collision collision, Ram plow, Collider blade)
		{
			if (plow == null || !plow.isActiveAndEnabled || blade == null || !blade.enabled ||
				Vector3.Dot(player.transform.forward, trailer.forward) < 0.6f ||
				trailer.InverseTransformPoint(player.transform.position).z >= Rear)
			{
				return 0f;
			}
			for (int i = 0; i < collision.contactCount; i++)
			{
				ContactPoint contact = collision.GetContact(i);
				if (contact.thisCollider == rearBumperCollider && contact.otherCollider == blade &&
					Mathf.Abs(Vector3.Dot(collision.relativeVelocity, contact.normal)) >= plow.minImpactSpeed)
				{
					return Stats.Get(Stat.RamDamage, plow.damage);
				}
			}
			return 0f;
		}

		internal float RearSpikeDamage(CarControllerNew player, Spike spike, float truckSpeed)
		{
			Vector3 forward = player.transform.forward;
			if (trailer.InverseTransformPoint(player.transform.position).z >= Rear || Vector3.Dot(forward, trailer.forward) < 0.6f)
			{
				return 0f;
			}
			float closing = Vector3.Dot(player.rb.linearVelocity - trailer.forward * truckSpeed, trailer.forward);
			if (spike != null && spike.isActiveAndEnabled && !spike.Impaling && closing >= spike.minImpaleSpeed)
			{
				// The stock spike ray requires an EnemyController. Intersect its reach against the boss's rear frame.
				Vector3 origin = spike.transform.position - forward;
				Ray reach = new Ray(trailer.InverseTransformPoint(origin), trailer.InverseTransformDirection(forward));
				if (RearBumper.IntersectRay(reach, out float distance) && distance <= spike.length + 1f &&
					!Physics.Raycast(origin, forward, distance, LayerMask.GetMask("Enemy"), QueryTriggerInteraction.Ignore))
				{
					return Stats.Get(Stat.RamDamage, spike.pierceDamage) * Mathf.Max(0.25f, Mathf.Clamp01(closing / spike.fullSpeed));
				}
			}
			return 0f;
		}

		internal float WheelRamDamage(CarControllerNew player, Collision collision, Vector3 approach, Ram plow, Collider blade)
		{
			float damage = 0f;
			Transform car = player.transform;
			for (int i = 0; i < collision.contactCount; i++)
			{
				ContactPoint contact = collision.GetContact(i);
				if (!wheelColliders.TryGetValue(contact.thisCollider, out float bonus) || car.InverseTransformPoint(contact.point).z < 2.5f)
				{
					continue;
				}
				float closing = Mathf.Abs(Vector3.Dot(collision.relativeVelocity, contact.normal));
				Vector3 inward = Vector3.Dot(contact.point - player.rb.worldCenterOfMass, contact.normal) < 0f
					? -contact.normal : contact.normal;
				if (closing < 7f || Vector3.Dot(car.forward, inward) < 0.35f || Vector3.Dot(approach, inward) < 2f)
				{
					continue;
				}
				float hit = Mathf.Lerp(10f, 22f, Mathf.InverseLerp(7f, 35f, closing));
				if (plow != null && plow.isActiveAndEnabled && contact.otherCollider == blade && closing >= plow.minImpactSpeed)
				{
					hit += Mathf.Clamp(Stats.Get(Stat.RamDamage, plow.damage) * 0.5f, 8f, 35f);
				}
				damage = Mathf.Max(damage, hit * bonus);
			}
			return damage;
		}

		internal float SpikeWheelDamage(CarControllerNew player, Spike spike, float truckSpeed)
		{
			if (spike == null || !spike.isActiveAndEnabled || spike.Impaling)
			{
				return 0f;
			}
			Vector3 forward = player.transform.forward;
			float closing = Vector3.Dot(player.rb.linearVelocity - tractor.forward * truckSpeed, forward);
			if (closing < spike.minImpaleSpeed || !Physics.Raycast(spike.transform.position, forward, out RaycastHit hit,
				spike.length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
				!wheelColliders.TryGetValue(hit.collider, out float bonus))
			{
				return 0f;
			}
			return (22f + Mathf.Clamp(Stats.Get(Stat.RamDamage, spike.pierceDamage) * 0.5f *
				Mathf.Clamp01(closing / spike.fullSpeed), 8f, 35f)) * bonus;
		}

		/// <summary>
		/// A rocket's step from <paramref name="from"/> to <paramref name="to"/> crossing the trailer's rear face (doors and frame or the
		/// open half) from behind: where it meets it. Rockets use this plane to detonate at the doorway.
		/// </summary>
		internal bool RearCrossing(Vector3 from, Vector3 to, out Vector3 point, out Vector3 normal)
		{
			point = default;
			normal = -trailer.forward;
			Vector3 a = trailer.InverseTransformPoint(from), b = trailer.InverseTransformPoint(to);
			if (a.z >= Rear || b.z < Rear || b.z - a.z < 0.001f)
			{
				return false;
			}
			Vector3 entry = Vector3.Lerp(a, b, (Rear - a.z) / (b.z - a.z));
			if (Mathf.Abs(entry.x) > 4.28f || entry.y < 4.19f || entry.y > 13.56f)
			{
				return false;
			}
			point = trailer.TransformPoint(entry - Vector3.forward * 0.05f);
			return true;
		}

		/// <summary>
		/// How far a blast at <paramref name="at"/> is from the Yeti, or -1 where it can't reach him: the door must be open and the blast
		/// inside the bay, or behind the truck with a straight line to him through the open half (the closed leaf and walls shield him).
		/// </summary>
		internal float BlastReach(Vector3 at, float door)
		{
			if (door < 1f)
			{
				return -1f;
			}
			Vector3 aim = AimPoint;
			Vector3 local = trailer.InverseTransformPoint(at), target = trailer.InverseTransformPoint(aim);
			bool inBay = local.z >= Rear && local.z <= target.z + 6f && Mathf.Abs(local.x) <= 4.3f && local.y >= 4.19f && local.y <= 13.56f;
			if (!inBay)
			{
				if (local.z >= Rear || target.z - local.z < 0.001f)
				{
					return -1f;
				}
				Vector3 entry = Vector3.Lerp(local, target, (Rear - local.z) / (target.z - local.z));
				if (entry.x >= 0f || entry.x < -3.9f || entry.y < 4.57f || entry.y > 13.1f)
				{
					return -1f;
				}
			}
			return Mathf.Max(0f, Vector3.Distance(at, aim) - 1.8f);
		}

		internal bool UsesRearGeometry(Ray ray) => trailer.InverseTransformPoint(ray.origin).z < Rear &&
			Vector3.Dot(trailer.forward, ray.direction) > 0f;

		internal bool Shot(Ray ray, float reach, bool bayExposed, out Vector3 point, out bool exposed)
		{
			point = default;
			exposed = false;
			float nearest = reach;
			bool ice = RoofCoverHit(ray, ref nearest);
			if (!UsesRearGeometry(ray))
			{
				point = ice ? ray.GetPoint(nearest) : default;
				return ice;
			}
			foreach (ShotSurface surface in rearSurfaces)
			{
				surface.Hit(ray, ref nearest);
			}
			exposed = baySkin.Hit(ray, ref nearest) && bayExposed;
			if (nearest >= reach)
			{
				return false;
			}
			point = ray.GetPoint(nearest);
			return true;
		}

		private Transform Part(Transform parent, string name, string model, Material[] materials, Vector3 position = default, bool shotSurface = false)
		{
			var part = PackedMesh.ReadMesh(name, model, materials, Scale, assets, keepReadable: shotSurface);
			Transform visual = Attach(parent, name, part.mesh, part.materials, position);
			if (shotSurface)
			{
				rearSurfaces.Add(new ShotSurface(visual, part.mesh, assets));
			}
			return visual;
		}

		private static Transform Attach(Transform parent, string name, Mesh mesh, Material[] materials, Vector3 position)
		{
			GameObject part = new GameObject(name);
			part.transform.SetParent(parent, false);
			part.transform.localPosition = position * Scale;
			part.AddComponent<MeshFilter>().sharedMesh = mesh;
			part.AddComponent<MeshRenderer>().sharedMaterials = materials;
			return part.transform;
		}

		private Material MakeMaterial(Shader shader, Color color, Texture2D texture = null)
		{
			// Use the same lit shader as Stadium's floor, which is available in the player build.
			Material material = new Material(shader) { color = color, hideFlags = HideFlags.HideAndDontSave };
			assets.Add(material);
			if (texture != null)
			{
				material.SetTexture("_BaseMap", texture);
			}
			material.SetFloat("_Smoothness", 0.10f);
			return material;
		}

		private Texture2D LoadTexture(string folder, string name)
		{
			byte[] png = File.ReadAllBytes(Path.Combine(folder, "textures", name));
			Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, true)
			{
				name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
				hideFlags = HideFlags.HideAndDontSave,
			};
			assets.Add(texture);
			if (!ImageConversion.LoadImage(texture, png, true))
			{
				throw new InvalidDataException("Could not read " + name);
			}
			return texture;
		}

		private readonly List<Collider> bodyColliders = new List<Collider>();

		/// <summary>Report native rigidbody contacts for boss damage scoring.</summary>
		private sealed class Contacts : MonoBehaviour
		{
			internal BossTruck Truck;
			private void OnCollisionEnter(Collision collision) => Truck.TruckContact?.Invoke(collision);
		}

		private void OnDestroy() => ReleaseAssets();

		private void ReleaseAssets()
		{
			foreach (Object asset in assets)
			{
				Object.Destroy(asset);
			}
			assets.Clear();
		}
	}
}
