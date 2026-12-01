using System;
using System.Collections;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// A tractor trailer as physics (the owner, 2026-12-01: "you will do full physics"): the tractor and the trailer each a rigidbody of
	/// its own, joined at the kingpin by a <see cref="ConfigurableJoint"/> on the trailer, standing and driving on raycast wheels of its own
	/// (the enemy car's controller is a car's: it can't be a truck).
	///
	/// <para>The coupling: the joint's anchor is the kingpin at the fifth wheel's height, set by hand on both bodies (never worked out again
	/// from a pose, so a floating-origin shift can't move it). Locked in all three directions (the jaws hold the pin); about the axis across
	/// the truck (pitch) it rocks ±<see cref="PitchLimit"/>° as a fifth wheel does on its trunnions; about the vertical (yaw, the articulation)
	/// it swings free to ±<see cref="YawLimit"/>°, where the cab's corner meets the van's nose (a jackknife's stop); about the length (roll)
	/// it gives ±<see cref="RollLimit"/>° only, so a trailer going over pulls the tractor over with it. The two bodies don't collide with each
	/// other. A hit hard enough breaks it (<see cref="BreakG"/>: the trailer torn loose). PhysX can let a joint stretch under a big hit with
	/// masses this unequal: more solver iterations on both bodies, and each physics step a kingpin pulled more than <see cref="Stretch"/> from
	/// the fifth wheel is put back on it (Unity 6 has no joint projection).</para>
	///
	/// <para>The wheels: ten contacts (the steer axle's two, the drive tandem's four, the trailer tandem's four, a pair of duals one contact),
	/// each a spring and damper along the body's up from a raycast, set so that at rest each body's origin stands on the ground as the model
	/// has it. The tyre's grip at each: across, what cancels its sideways slip (a share of it each step, never more than the friction allows);
	/// along, the engine on the drive tandem and the brakes on every wheel (tractor and trailer together, as air brakes do); the two together
	/// never past the friction circle, so a wheel that asks too much slides. Nothing is scripted: a jackknife is the drive tandem sliding
	/// under braking or a hit, the trailer pushing on the pin; a rollover is the grip at the ground against a centre of mass 2 m up over
	/// wheels 1.8 m apart (a loaded van tips at about 0.45 g, a car slides first).</para>
	///
	/// <para>Driven as a physics car is (<see cref="TrafficBody"/>): its micro agent decides; it steers by pure pursuit along the way ahead,
	/// from the drive tandem on the tractor's wheelbase, and works its pedals from the driver's acceleration, slowing to take a bend at no
	/// more than <see cref="BendG"/> across. Its reading for the micro is the point a car's half length behind its nose (what the simulation
	/// poses a truck by). Damage from every hit's impulse (<see cref="Hit"/>); its health gone, a wreck: flames and smoke copied from the
	/// enemy car's, exploding after a while.</para>
	/// </summary>
	internal sealed class TruckBody : MonoBehaviour
	{
		/// <summary>The fifth wheel's play (degrees): pitch, the jackknife stop, roll.</summary>
		internal const float PitchLimit = 12f, YawLimit = 80f, RollLimit = 3f;
		/// <summary>The joint breaks at this many times the whole rig's weight.</summary>
		internal const float BreakG = 6f;
		/// <summary>The kingpin put back on the fifth wheel past this (units).</summary>
		internal const float Stretch = 0.5f;
		/// <summary>The most across a truck takes a bend at (g): well short of tipping.</summary>
		internal const double BendG = 0.2;
		/// <summary>Real masses (kg): a day cab with its fuel, a 53-foot van loaded (the rig near the US limit of 80,000 lb).</summary>
		internal const float TractorKg = 8000f, TrailerKg = 27000f;
		/// <summary>The tyres' friction (dry road).</summary>
		private const float Mu = 0.8f;
		/// <summary>The springs' static sag and travel (units), and their damping (a share of critical).</summary>
		private const float Sag = 0.45f, Travel = 1.2f, Damping = 0.45f;
		/// <summary>The hardest the brakes stop (a share of g) and the engine's most (units a second²).</summary>
		private const float BrakeG = 0.6f;
		private static readonly float MostAccel = (float)Driver.Accel;
		/// <summary>
		/// The speed change of a hit (units a second) under which it does nothing. Its health is the cab's (the owner: the trailer takes no
		/// damage, the cab twice a car's health, <see cref="CabHealths"/> of the enemy car's), set as it is made (<see cref="SetHealth"/>).
		/// </summary>
		internal const float HitFrom = 2.5f * 3.3f, CabHealths = 2f;
		/// <summary>
		/// The gravity a truck feels (units a second²): real gravity at the world's scale (9.81 m/s², 3.3 units a metre), or the scene's if
		/// that is more. A truck's springs, grip, tipping and bends are worked out at real scale; whatever the scene's gravity leaves short is
		/// added to both bodies each physics step, so a truck neither floats over bumps nor tips in an ordinary bend whatever the game sets.
		/// </summary>
		internal static float G => Mathf.Max(-Physics.gravity.y, 9.81f * 3.3f);
		/// <summary>How long a wreck burns before it explodes and goes.</summary>
		private const float ExplodeAfter = 8f;

		internal TrafficCars Owner;
		internal int Car = -1;
		internal Rigidbody Tractor, Trailer;
		internal ConfigurableJoint Joint;
		internal Transform[] TractorWheels, TrailerWheels;
		internal bool[] Steers;
		internal Light Headlight;
		internal float Health = 200f, MaxHealth = 200f;
		/// <summary>The enemy car's health (a hit from something with no rule of the game's is reckoned in it).</summary>
		internal float CarHealth = 100f;
		/// <summary>The engine smoke's emission as copied (it grows as the cab is hurt).</summary>
		internal float SmokeRate;
		internal bool Alive = true;
		/// <summary>Out of the day (wrecked, torn apart, on its side, stuck): no driver, on its brakes.</summary>
		internal bool Loose;
		/// <summary>The trailer torn off at the pin.</summary>
		internal bool Parted;
		/// <summary>Knocked off its line and finding its way back, how far off it is.</summary>
		internal bool Astray;
		internal double Off;
		private Micro.Rejoin rejoin;
		/// <summary>Seconds since it was made or last changed hands (a stand-in with no states past a while is dropped).</summary>
		internal float Age;

		/// <summary>
		/// A stand-in (in a room): another machine (<see cref="RemoteFrom"/>) has this truck's bodies; here both are kinematic, moved to its
		/// tractor's and trailer's states played back (<see cref="Play"/>, <see cref="PlayTrailer"/>), a wall to hit whose hits go there.
		/// </summary>
		internal bool Remote;
		internal ulong RemoteFrom;
		internal readonly TrafficRoom.Playback Play = new TrafficRoom.Playback(), PlayTrailer = new TrafficRoom.Playback();
		private Vector3 coastTractor, coastTrailer;
		private float coastLeft;

		/// <summary>Its way ahead (world x, z) and how many points; the driver's acceleration (units a second²).</summary>
		internal readonly double[] WayX = new double[16], WayZ = new double[16];
		internal int Ways;
		internal float Want;

		internal int GroundMask;
		internal ParticleSystem Smoke, Fire;
		internal GameObject SmallBang, BigBang;
		internal AudioClip DestroySound;
		internal AudioClip[] ExplodedSounds;

		private float steer, spin;
		private bool smoking;

		/// <summary>The enemy car's component on the cab, so the game's weapons find it (<see cref="TruckDamage"/>): not alive once wrecked.</summary>
		internal EnemyController Enemy;
		/// <summary>The enemy car's effects (its tyre burst's puff and sound).</summary>
		internal EnemyCarEffectController TyreFx;

		/// <summary>Every truck's bodies in the scene, physics or stand-in (the guns test their tyres).</summary>
		internal static readonly System.Collections.Generic.List<TruckBody> Live = new System.Collections.Generic.List<TruckBody>();

		/// <summary>
		/// A burst tyre comes back after this (seconds; the traffic's cars' too, set in their physics step). The owner: the game's 6 s
		/// came back "within seconds"; not forever either.
		/// </summary>
		internal const float TyreDead = 45f;
		/// <summary>Each drawn wheel's time left burst (seconds): the tractor's, then the trailer's.</summary>
		private float[] tractorDead, trailerDead;

		private void OnEnable()
		{
			Live.Add(this);
		}

		private void OnDisable()
		{
			Live.Remove(this);
		}

		/// <summary>Smoking (hurt): sent in its states, so its stand-ins smoke too.</summary>
		internal bool Smoking => smoking;

		/// <summary>One tyre contact: where it hangs in its body's frame (the wheel's middle at rest), its wheels drawn there, whether it steers or drives.</summary>
		private struct Wheel
		{
			public Vector3 At;
			public bool Steers, Drives;
			public float Last;
			public int[] Drawn;
		}

		private Wheel[] front, back;
		private float kT, cT, kR, cR;

		/// <summary>The pose point (a car's half length behind the nose) in the tractor's frame.</summary>
		internal static Vector3 PosePoint => new Vector3(0f, 0f, TruckModel.TractorEnds[1] * TruckMesh.Scale - (float)Lanes.Axle);

		/// <summary>The kingpin at the fifth wheel's height: in the tractor's frame and in the trailer's.</summary>
		private static Vector3 KingTractor => TruckMesh.Kingpin + new Vector3(0f, TruckModel.Kingpin[1] * TruckMesh.Scale, 0f);
		private static Vector3 KingTrailer => new Vector3(0f, TruckModel.Kingpin[1] * TruckMesh.Scale, 0f);

		/// <summary>
		/// Sets the bodies up once they are made (<see cref="TrafficCars"/> builds the objects): masses for the game's car's (<paramref
		/// name="kgToMass"/> its mass a kilogram), centres of mass and inertia, the joint, the wheels' contacts and springs.
		/// </summary>
		internal void Setup(float kgToMass)
		{
			float s = TruckMesh.Scale;
			float g = G;
			Tractor.mass = TractorKg * kgToMass;
			Trailer.mass = TrailerKg * kgToMass;
			// The tractor's weight low and forward of the tandem (the engine over the steer axle); the loaded van's 2 m up, about mid-length.
			Tractor.centerOfMass = new Vector3(0f, 1.0f, 1.6f) * s;
			Trailer.centerOfMass = new Vector3(0f, 2.0f, -7.0f) * s;
			Tractor.inertiaTensor = Box(Tractor.mass, 2.5f * s, 2.4f * s, 7.1f * s);
			Trailer.inertiaTensor = Box(Trailer.mass, 2.6f * s, 3.2f * s, 16.2f * s);
			Tractor.inertiaTensorRotation = Quaternion.identity;
			Trailer.inertiaTensorRotation = Quaternion.identity;
			foreach (Rigidbody rb in new[] { Tractor, Trailer })
			{
				rb.solverIterations = 16;
				rb.solverVelocityIterations = 4;
				rb.interpolation = RigidbodyInterpolation.Interpolate;
				rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
				rb.maxAngularVelocity = 7f;
			}
			Joint = Trailer.gameObject.AddComponent<ConfigurableJoint>();
			Joint.connectedBody = Tractor;
			Joint.autoConfigureConnectedAnchor = false;
			Joint.anchor = KingTrailer;
			Joint.connectedAnchor = KingTractor;
			Joint.axis = Vector3.right;
			Joint.secondaryAxis = Vector3.up;
			Joint.xMotion = Joint.yMotion = Joint.zMotion = ConfigurableJointMotion.Locked;
			Joint.angularXMotion = Joint.angularYMotion = Joint.angularZMotion = ConfigurableJointMotion.Limited;
			Joint.lowAngularXLimit = new SoftJointLimit { limit = -PitchLimit };
			Joint.highAngularXLimit = new SoftJointLimit { limit = PitchLimit };
			Joint.angularYLimit = new SoftJointLimit { limit = YawLimit };
			Joint.angularZLimit = new SoftJointLimit { limit = RollLimit };
			Joint.enableCollision = false;
			Joint.enablePreprocessing = false;
			Joint.breakForce = BreakG * (Tractor.mass + Trailer.mass) * g;
			Joint.breakTorque = BreakG * (Tractor.mass + Trailer.mass) * g * 3f * s;

			front = Contacts(TruckModel.TractorWheels, true);
			back = Contacts(TruckModel.TrailerWheels, false);
			// Each body's springs hold its share of the weight at the sag: the trailer's tandem takes all of the van's less what the fifth
			// wheel carries (its centre of mass 7 m back of the pin, the tandem 13: 46%), the tractor its own and that share.
			float kingShare = 0.46f * Trailer.mass;
			kT = (Tractor.mass + kingShare) * g / (front.Length * Sag);
			kR = (Trailer.mass - kingShare) * g / (back.Length * Sag);
			cT = Damping * 2f * Mathf.Sqrt(kT * (Tractor.mass + kingShare) / front.Length);
			cR = Damping * 2f * Mathf.Sqrt(kR * (Trailer.mass - kingShare) / back.Length);
		}

		private static Vector3 Box(float m, float w, float h, float l)
		{
			return new Vector3(m / 12f * (h * h + l * l), m / 12f * (w * w + l * l), m / 12f * (w * w + h * h));
		}

		/// <summary>The contacts from a wheel list: a pair of duals (two wheels of one axle on one side) one contact.</summary>
		private Wheel[] Contacts(float[] list, bool tractor)
		{
			int n = list.Length / 3;
			var made = new System.Collections.Generic.List<Wheel>();
			var used = new bool[n];
			for (int i = 0; i < n; i++)
			{
				if (used[i])
				{
					continue;
				}
				Vector3 at = TruckMesh.WheelAt(list, i, out bool steers);
				var drawn = new System.Collections.Generic.List<int> { i };
				used[i] = true;
				for (int j = i + 1; j < n; j++)
				{
					Vector3 other = TruckMesh.WheelAt(list, j, out bool _);
					if (!used[j] && Mathf.Abs(other.z - at.z) < 0.01f && Mathf.Sign(other.x) == Mathf.Sign(at.x))
					{
						used[j] = true;
						drawn.Add(j);
						at.x = (at.x + other.x) * 0.5f;
					}
				}
				made.Add(new Wheel { At = at, Steers = steers, Drives = tractor && !steers, Drawn = drawn.ToArray() });
			}
			return made.ToArray();
		}

		/// <summary>Its reading for the micro: the pose point, the way the tractor faces, its velocity there; upright and alive.</summary>
		internal Micro.Reading Reading(double at)
		{
			Vector3 p = Tractor.transform.TransformPoint(PosePoint);
			Origin.World(p, out double x, out double z);
			Vector3 f = Tractor.transform.forward;
			float fl = Mathf.Max(1e-4f, Mathf.Sqrt(f.x * f.x + f.z * f.z));
			Vector3 vel = Tractor.GetPointVelocity(p);
			return new Micro.Reading { X = x, Z = z, Hx = f.x / fl, Hz = f.z / fl, Vx = vel.x, Vz = vel.z, At = at, Upright = Alive && !Parted && Tractor.transform.up.y > 0.5f && Trailer.transform.up.y > 0.5f };
		}

		/// <summary>The trailer as a body in the road for the micro's drivers (when the truck is out of its day, or astray across the lanes).</summary>
		internal Micro.Body TrailerBody()
		{
			float s = TruckMesh.Scale;
			float mid = (TruckModel.TrailerEnds[0] + TruckModel.TrailerEnds[1]) * 0.5f * s;
			Vector3 p = Trailer.transform.TransformPoint(new Vector3(0f, 0f, mid));
			Origin.World(p, out double x, out double z);
			Vector3 f = Trailer.transform.forward, v = Trailer.linearVelocity;
			float fl = Mathf.Max(1e-4f, Mathf.Sqrt(f.x * f.x + f.z * f.z));
			return new Micro.Body { X = x, Z = z, Hx = f.x / fl, Hz = f.z / fl, Vx = v.x, Vz = v.z, HalfLong = (TruckModel.TrailerEnds[1] - TruckModel.TrailerEnds[0]) * 0.5f * s, HalfWide = TruckModel.HalfWidth * s };
		}

		/// <summary>The tractor as a body in the road (out of its day).</summary>
		internal Micro.Body TractorBody()
		{
			float s = TruckMesh.Scale;
			float mid = (TruckModel.TractorEnds[0] + TruckModel.TractorEnds[1]) * 0.5f * s;
			Vector3 p = Tractor.transform.TransformPoint(new Vector3(0f, 0f, mid));
			Origin.World(p, out double x, out double z);
			Vector3 f = Tractor.transform.forward, v = Tractor.linearVelocity;
			float fl = Mathf.Max(1e-4f, Mathf.Sqrt(f.x * f.x + f.z * f.z));
			return new Micro.Body { X = x, Z = z, Hx = f.x / fl, Hz = f.z / fl, Vx = v.x, Vz = v.z, HalfLong = (TruckModel.TractorEnds[1] - TruckModel.TractorEnds[0]) * 0.5f * s, HalfWide = TruckModel.HalfWidth * s };
		}

		/// <summary>Puts the rig where it is drawn (the tractor's and the trailer's poses), each body moving along its way at <paramref name="speed"/>.</summary>
		internal void Place(Vector3 tractorAt, Quaternion tractorTurn, Vector3 trailerAt, Quaternion trailerTurn, float speed)
		{
			Tractor.transform.SetPositionAndRotation(tractorAt, tractorTurn);
			Trailer.transform.SetPositionAndRotation(trailerAt, trailerTurn);
			Tractor.position = tractorAt;
			Tractor.rotation = tractorTurn;
			Trailer.position = trailerAt;
			Trailer.rotation = trailerTurn;
			Tractor.linearVelocity = tractorTurn * Vector3.forward * speed;
			Trailer.linearVelocity = trailerTurn * Vector3.forward * speed;
			Tractor.angularVelocity = Vector3.zero;
			Trailer.angularVelocity = Vector3.zero;
		}

		/// <summary>Out of the day: no driver, on its brakes (a wreck rolls free).</summary>
		internal void Loosen()
		{
			// Its car kept: in a room its states go out under it while it lies loose (TrafficLive.LooseBy).
			Loose = true;
			Ways = 0;
			Want = 0f;
			if (Headlight != null && !Alive)
			{
				Headlight.enabled = false;
			}
		}

		/// <summary>
		/// Starts as a stand-in for truck <paramref name="car"/>, whose bodies machine <paramref name="from"/> has: both bodies kinematic, the
		/// joint never breaking here (the machine with the bodies breaks it; its trailer's states show it), put where the states say by the
		/// caller (<see cref="Place"/>).
		/// </summary>
		internal void BeginRemote(int car, ulong from)
		{
			Car = car;
			Kinematic(true);
			Remote = true;
			RemoteFrom = from;
			Age = 0f;
			coastLeft = 0f;
			Play.Clear();
			PlayTrailer.Clear();
		}

		/// <summary>
		/// This machine's truck handed on (or its take lost to machine <paramref name="from"/>'s in the same step): a stand-in from here,
		/// carrying on as it was going until the new driver's states come.
		/// </summary>
		internal void ToRemote(ulong from)
		{
			coastTractor = Tractor.linearVelocity;
			coastTrailer = Trailer.linearVelocity;
			coastLeft = (float)TrafficRoom.Playback.Coast;
			Kinematic(true);
			Remote = true;
			RemoteFrom = from;
			Age = 0f;
			Astray = false;
			rejoin = default;
			Ways = 0;
			Want = 0f;
			Play.Clear();
			PlayTrailer.Clear();
		}

		/// <summary>
		/// The truck handed to this machine: its stand-in drives from here, both bodies at their newest states' velocities (or still coasting as
		/// it was handed off), its health and smoke kept.
		/// </summary>
		internal void FromRemote()
		{
			Vector3 vt = coastLeft > 0f ? coastTractor : Vector3.zero, vr = coastLeft > 0f ? coastTrailer : Vector3.zero;
			if (Play.Count > 0)
			{
				TrafficRoom.State s = Play.Newest;
				vt = new Vector3(s.Vx, s.Vy, s.Vz);
				Health = Mathf.Max(1f, Mathf.Min(Health, s.Health * MaxHealth / 100f));
			}
			if (PlayTrailer.Count > 0)
			{
				TrafficRoom.State s = PlayTrailer.Newest;
				vr = new Vector3(s.Vx, s.Vy, s.Vz);
			}
			else if (Play.Count > 0)
			{
				vr = vt;
			}
			Remote = false;
			RemoteFrom = 0UL;
			Play.Clear();
			PlayTrailer.Clear();
			coastLeft = 0f;
			Age = 0f;
			Loose = false;
			Kinematic(false);
			Tractor.linearVelocity = vt;
			Trailer.linearVelocity = vr;
			Tractor.angularVelocity = Vector3.zero;
			Trailer.angularVelocity = Vector3.zero;
		}

		/// <summary>
		/// Both bodies kinematic (a stand-in: speculative contacts, the only kind a kinematic body takes; the joint unbreakable) or dynamic
		/// again (continuous contacts, the joint breaking at <see cref="BreakG"/>).
		/// </summary>
		private void Kinematic(bool on)
		{
			foreach (Rigidbody rb in new[] { Tractor, Trailer })
			{
				if (on)
				{
					rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
					rb.isKinematic = true;
				}
				else
				{
					rb.isKinematic = false;
					rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
				}
			}
			if (Joint != null)
			{
				float g = G;
				Joint.breakForce = on ? Mathf.Infinity : BreakG * (Tractor.mass + Trailer.mass) * g;
				Joint.breakTorque = on ? Mathf.Infinity : BreakG * (Tractor.mass + Trailer.mass) * g * 3f * TruckMesh.Scale;
			}
		}

		/// <summary>
		/// A stand-in's physics step: each body moved to its states played back (a body with no states yet coasting, then the trailer hung
		/// on the tractor's kingpin as it is); the smoke and the wreck as the machine with the bodies has them; the wheels turned by its speed.
		/// </summary>
		private void StandIn(float dt)
		{
			double clock = Owner != null ? Owner.FixedClock : Time.realtimeSinceStartupAsDouble;
			bool hasT = Play.Count > 0 && Play.Sample(clock, out TrafficRoom.State st) ? MoveTo(Tractor, st) : false;
			bool hasR = PlayTrailer.Count > 0 && PlayTrailer.Sample(clock, out TrafficRoom.State sr) ? MoveTo(Trailer, sr) : false;
			if (coastLeft > 0f)
			{
				coastLeft -= dt;
				if (!hasT)
				{
					Tractor.MovePosition(Tractor.position + coastTractor * dt);
				}
				if (!hasR)
				{
					Trailer.MovePosition(Trailer.position + coastTrailer * dt);
				}
			}
			else if (hasT && !hasR && !Parted)
			{
				Trailer.MovePosition(Tractor.position + Tractor.rotation * TruckMesh.Kingpin);
			}
			if (Play.Count == 0)
			{
				return;
			}
			TrafficRoom.State s = Play.Newest;
			// Its health is sent as a share of the cab's (states carry 0 to 100).
			Health = s.Health * MaxHealth / 100f;
			if (s.Hurt && Alive)
			{
				smoking = true;
				EngineSmoke();
			}
			if (!s.Alive && Alive)
			{
				Wreck();
			}
			float v = Vector3.Dot(new Vector3(s.Vx, s.Vy, s.Vz), Tractor.transform.forward);
			spin = Mathf.Repeat(spin + v * dt / (TruckModel.TyreRadius * TruckMesh.Scale) * Mathf.Rad2Deg, 360f);
			foreach (Transform w in TractorWheels)
			{
				w.localRotation = Quaternion.Euler(spin, 0f, 0f);
			}
			foreach (Transform w in TrailerWheels)
			{
				w.localRotation = Quaternion.Euler(spin, 0f, 0f);
			}
		}

		/// <summary>A stand-in's body to its state: kinematic moves (it pushes and is a wall), a jump if the states skipped far.</summary>
		private static bool MoveTo(Rigidbody rb, TrafficRoom.State s)
		{
			Vector3 to = Origin.Local(s.X, s.Y, s.Z);
			Quaternion q = new Quaternion(s.Qx, s.Qy, s.Qz, s.Qw);
			if ((to - rb.position).sqrMagnitude > 15f * 15f)
			{
				rb.transform.SetPositionAndRotation(to, q);
				rb.position = to;
				rb.rotation = q;
			}
			else
			{
				rb.MovePosition(to);
				rb.MoveRotation(q);
			}
			return true;
		}

		private void FixedUpdate()
		{
			if (Tractor == null || Trailer == null)
			{
				return;
			}
			float dt = Time.fixedDeltaTime;
			Age += dt;
			Tyres(dt);
			if (Remote)
			{
				StandIn(dt);
				return;
			}
			if (Joint != null && !Parted)
			{
				// No stretching at the pin (see the summary).
				Vector3 a = Tractor.transform.TransformPoint(KingTractor), b = Trailer.transform.TransformPoint(KingTrailer);
				Vector3 gap = a - b;
				if (gap.sqrMagnitude > Stretch * Stretch)
				{
					Trailer.position += gap;
					// Its velocity at the pin the tractor's there, its turning kept.
					Trailer.linearVelocity += Tractor.GetPointVelocity(a) - Trailer.GetPointVelocity(b);
				}
			}
			// The gravity the scene leaves short of real (see G).
			Vector3 extra = new Vector3(0f, -(G + Physics.gravity.y), 0f);
			if (extra.y < 0f)
			{
				Tractor.AddForce(extra, ForceMode.Acceleration);
				Trailer.AddForce(extra, ForceMode.Acceleration);
			}
			float drive = 0f, brake = 0f;
			bool hold = false;
			float v = Vector3.Dot(Tractor.linearVelocity, Tractor.transform.forward);
			if (Loose || !Alive)
			{
				steer = Mathf.Lerp(steer, 0f, Mathf.Clamp01(dt * 4f));
				brake = Alive ? BrakeG : 0.05f;
				hold = Alive;
			}
			else if (Astray)
			{
				Rejoin(dt, v, out drive, out brake, out hold);
			}
			else
			{
				Steer(dt, v);
				Pedals(v, out drive, out brake, out hold);
			}
			float g = G;
			// The engine pulls the whole rig through the drive tandem; the brakes stop each body with its own wheels.
			float driveForce = drive * (Tractor.mass + (Parted ? 0f : Trailer.mass));
			int drives = 0;
			foreach (Wheel w in front)
			{
				drives += w.Drives ? 1 : 0;
			}
			Wheels(Tractor, front, kT, cT, steer, drives > 0 ? driveForce / drives : 0f, brake * g, hold, dt);
			Wheels(Trailer, back, kR, cR, 0f, 0f, brake * g, hold, dt);
			spin = Mathf.Repeat(spin + v * dt / (TruckModel.TyreRadius * TruckMesh.Scale) * Mathf.Rad2Deg, 360f);
		}

		/// <summary>
		/// One body's tyre contacts for a physics step: the spring and damper from each raycast, the grip across and along at the ground (the
		/// engine's share on the driving ones, the brakes on all), inside the friction circle; the wheels drawn where they touch.
		/// </summary>
		private void Wheels(Rigidbody rb, Wheel[] ws, float k, float c, float steerDeg, float drivePer, float brakeAccel, bool hold, float dt)
		{
			Transform t = rb.transform;
			Vector3 up = t.up;
			float mPer = rb.mass / ws.Length;
			float r = TruckModel.TyreRadius * TruckMesh.Scale;
			for (int i = 0; i < ws.Length; i++)
			{
				Wheel w = ws[i];
				// From a little over the wheel's middle down: d is how far the wheel hangs below its place in the model (0 at rest under
				// the weight, the spring then holding k Sag), negative pushed up into the arch.
				Vector3 top = t.TransformPoint(w.At + new Vector3(0f, Travel, 0f));
				float d;
				if (Physics.Raycast(top, -up, out RaycastHit hit, Travel + r + Travel, GroundMask, QueryTriggerInteraction.Ignore))
				{
					d = Mathf.Max(-Travel, hit.distance - Travel - r);
					float closing = (ws[i].Last - d) / dt;
					ws[i].Last = d;
					// A pair of duals with one burst holds half; a single burst tyre, nothing.
					float held = Held(rb == Tractor ? tractorDead : trailerDead, w.Drawn);
					float normal = held * Mathf.Max(0f, k * (Sag - d) + c * closing);
					rb.AddForceAtPosition(up * normal, hit.point, ForceMode.Force);
					// The tyre's ways at the ground.
					Vector3 fwd = t.forward;
					if (w.Steers && steerDeg != 0f)
					{
						fwd = Quaternion.AngleAxis(steerDeg, up) * fwd;
					}
					fwd = Vector3.ProjectOnPlane(fwd, hit.normal).normalized;
					Vector3 side = Vector3.Cross(hit.normal, fwd).normalized;
					Vector3 vel = rb.GetPointVelocity(hit.point);
					float vLong = Vector3.Dot(vel, fwd), vSide = Vector3.Dot(vel, side);
					// Across: what cancels half the slip this step (no more than the friction allows, below).
					float fy = -vSide * mPer / dt * 0.5f;
					float fx = 0f;
					if (hold && Mathf.Abs(vLong) < 2f)
					{
						fx = -vLong * mPer / dt * 0.5f;
					}
					else if (brakeAccel > 0f)
					{
						fx = -Mathf.Sign(vLong) * Mathf.Min(brakeAccel * mPer, Mathf.Abs(vLong) * mPer / dt * 0.5f);
					}
					if (w.Drives)
					{
						fx += drivePer;
					}
					// Rolling: a little always.
					fx -= vLong * mPer * 0.004f;
					float most = Mu * normal;
					float f2 = fx * fx + fy * fy;
					if (f2 > most * most && f2 > 1e-6f)
					{
						float scale = most / Mathf.Sqrt(f2);
						fx *= scale;
						fy *= scale;
					}
					rb.AddForceAtPosition(fwd * fx + side * fy, hit.point, ForceMode.Force);
				}
				else
				{
					d = Travel;
					ws[i].Last = d;
				}
				// The wheels drawn where they touch (their middle down by d less the sag from the model's place), turned and steered.
				foreach (int j in w.Drawn)
				{
					Transform wt = (rb == Tractor ? TractorWheels : TrailerWheels)[j];
					Vector3 at = TruckMesh.WheelAt(rb == Tractor ? TruckModel.TractorWheels : TruckModel.TrailerWheels, j, out bool _);
					wt.localPosition = new Vector3(at.x, at.y - d, at.z);
					wt.localRotation = Quaternion.Euler(0f, w.Steers ? steerDeg : 0f, 0f) * Quaternion.Euler(spin, 0f, 0f);
				}
			}
		}

		/// <summary>
		/// Pure pursuit from the drive tandem: the point along its way ahead a look-ahead off (further than a car's: a long wheelbase, a
		/// trailer behind), the arc through it, the steer axle's angle for that arc on the tractor's wheelbase.
		/// </summary>
		private void Steer(float dt, float v)
		{
			if (Ways == 0)
			{
				steer = Mathf.Lerp(steer, 0f, Mathf.Clamp01(dt * 6f));
				return;
			}
			Origin.World(Tractor.position, out double x, out double z);
			Vector3 f = Tractor.transform.forward;
			float fl = Mathf.Max(1e-4f, Mathf.Sqrt(f.x * f.x + f.z * f.z));
			double hx = f.x / fl, hz = f.z / fl;
			double look = Math.Max(24.0, Math.Min(70.0, 18.0 + 0.7 * Math.Max(0f, v)));
			int k = 0;
			while (k + 1 < Ways && (WayX[k] - x) * (WayX[k] - x) + (WayZ[k] - z) * (WayZ[k] - z) < look * look)
			{
				k++;
			}
			double tx = WayX[k] - x, tz = WayZ[k] - z, tl = Math.Sqrt(tx * tx + tz * tz);
			if (tl < 1.0)
			{
				return;
			}
			double cross = hz * tx - hx * tz, dot = hx * tx + hz * tz;
			double alpha = Math.Atan2(cross / tl, dot / tl);
			double wheelbase = TruckModel.TractorWheels[1] * TruckMesh.Scale;
			float want = Mathf.Clamp((float)(Math.Atan2(2.0 * wheelbase * Math.Sin(alpha), Math.Max(tl, 10.0)) * 180.0 / Math.PI), -35f, 35f);
			steer = Mathf.Lerp(steer, want, Mathf.Clamp01(dt * 6f));
		}

		/// <summary>
		/// The engine and brakes for the driver's acceleration, less what the hill gives, and no faster into a bend ahead than <see cref="BendG"/>
		/// across (a truck takes a bend slower than the cars the micro's drivers are; it reads back slower, and the cars behind follow it).
		/// </summary>
		private void Pedals(float v, out float drive, out float brake, out bool hold)
		{
			drive = brake = 0f;
			hold = false;
			float a = Want;
			// The bend ahead: the tightest turn along the way within braking reach.
			double vMax = double.MaxValue, g = G;
			for (int k = 1; k + 1 < Ways; k++)
			{
				double ax = WayX[k] - WayX[k - 1], az = WayZ[k] - WayZ[k - 1], bx = WayX[k + 1] - WayX[k], bz = WayZ[k + 1] - WayZ[k];
				double la = Math.Sqrt(ax * ax + az * az), lb = Math.Sqrt(bx * bx + bz * bz);
				if (la < 1e-3 || lb < 1e-3)
				{
					continue;
				}
				double turn = Math.Abs(Math.Atan2(ax * bz - az * bx, ax * bx + az * bz));
				double curv = turn / ((la + lb) * 0.5);
				if (curv < 1e-5)
				{
					continue;
				}
				double vb = Math.Sqrt(BendG * g / curv);
				// Reached at a comfortable braking from here.
				double dist = 6.0 * k;
				vMax = Math.Min(vMax, Math.Sqrt(vb * vb + 2.0 * Driver.Brake * 0.5 * dist));
			}
			if (v > vMax)
			{
				a = Mathf.Min(a, -(float)((v * v - vMax * vMax) / (2.0 * 12.0)));
			}
			if (a <= 0.05f && v < 0.6f)
			{
				hold = true;
				brake = BrakeG;
				return;
			}
			float hill = G * Tractor.transform.forward.y;
			float need = a + hill;
			if (need > 0f)
			{
				drive = Mathf.Min(need, MostAccel);
			}
			else
			{
				brake = Mathf.Min(BrakeG, -need / (float)g);
			}
		}

		/// <summary>Knocked off its line: back to it at a crawl along the way (<see cref="Micro.RejoinAim"/>); backing round, slowly (a trailer behind).</summary>
		private void Rejoin(float dt, float v, out float drive, out float brake, out bool hold)
		{
			drive = brake = 0f;
			hold = false;
			Origin.World(Tractor.position, out double x, out double z);
			Vector3 f = Tractor.transform.forward;
			float fl = Mathf.Max(1e-4f, Mathf.Sqrt(f.x * f.x + f.z * f.z));
			double hx = f.x / fl, hz = f.z / fl;
			bool back = Micro.RejoinAim(ref rejoin, x, z, hx, hz, v, Off, Ways, WayX, WayZ, dt, Want > 0.05f, out double tx, out double tz);
			double dx = tx - x, dz = tz - z;
			double alpha = Math.Atan2(hz * dx - hx * dz, hx * dx + hz * dz);
			float want = back ? (alpha >= 0.0 ? -30f : 30f) : Mathf.Clamp((float)(alpha * 180.0 / Math.PI), -35f, 35f);
			steer = Mathf.Lerp(steer, want, Mathf.Clamp01(dt * 4f));
			float g = G;
			float target = back ? -(float)Micro.RejoinBack * 0.6f : Mathf.Min((float)Micro.RejoinSpeed, Want > 0.05f ? (float)Micro.RejoinSpeed : 0f);
			if (Mathf.Abs(target) < 0.05f && Mathf.Abs(v) < 0.6f)
			{
				hold = true;
				brake = BrakeG;
				return;
			}
			float need = 1.5f * (target - v) + G * Tractor.transform.forward.y;
			if (Mathf.Sign(need) == Mathf.Sign(target) || Mathf.Abs(v) < 0.3f)
			{
				drive = Mathf.Clamp(need, -MostAccel * 0.5f, MostAccel * 0.5f);
			}
			else
			{
				brake = Mathf.Min(BrakeG, Mathf.Abs(need) / g);
			}
		}

		/// <summary>
		/// Wheel <paramref name="wheel"/>'s number (the tractor's drawn wheels from 0, the trailer's from <see cref="TrailerTyres"/>): whether a
		/// shot along <paramref name="shot"/> passes through it nearer than <paramref name="reach"/>, and how far along. Each tyre an ellipsoid
		/// its radius round and half its width across, as the enemy car's are tested; a burst one isn't there.
		/// </summary>
		internal bool TyreAlong(Ray shot, float reach, out int wheel, out float distance)
		{
			wheel = -1;
			distance = reach;
			if (!Alive || Tractor == null || Trailer == null || TractorWheels == null || TrailerWheels == null)
			{
				return false;
			}
			Along(shot, Tractor.transform, TractorWheels, tractorDead, 0, ref wheel, ref distance);
			Along(shot, Trailer.transform, TrailerWheels, trailerDead, TrailerTyres, ref wheel, ref distance);
			return wheel >= 0;
		}

		/// <summary>The trailer's wheels are numbered from this.</summary>
		internal const int TrailerTyres = 100;

		private static void Along(Ray shot, Transform body, Transform[] wheels, float[] dead, int first, ref int wheel, ref float distance)
		{
			float r = TruckModel.TyreRadius * TruckMesh.Scale, w = TruckModel.TyreWidth * 0.5f * TruckMesh.Scale;
			Quaternion inv = Quaternion.Inverse(body.rotation);
			Vector3 scale = new Vector3(1f / w, 1f / r, 1f / r);
			Vector3 dir = Vector3.Scale(inv * shot.direction, scale);
			for (int i = 0; i < wheels.Length; i++)
			{
				if (wheels[i] == null || (dead != null && dead[i] > 0f))
				{
					continue;
				}
				Vector3 o = Vector3.Scale(inv * (shot.origin - wheels[i].position), scale);
				// The ray against the unit sphere in the tyre's scaled frame (its parameter stays the world distance: dir is the world unit
				// direction scaled alike).
				float a = dir.sqrMagnitude, bq = Vector3.Dot(o, dir), disc = bq * bq - a * (o.sqrMagnitude - 1f);
				if (a <= 0f || disc < 0f)
				{
					continue;
				}
				float sq = Mathf.Sqrt(disc);
				float t = (-bq - sq) / a;
				if (t < 0f)
				{
					t = (-bq + sq) / a;
				}
				if (t >= 0f && t < distance)
				{
					distance = t;
					wheel = first + i;
				}
			}
		}

		/// <summary>
		/// Tyre <paramref name="wheel"/> shot out at <paramref name="at"/>: burst here (the puff and the bang, the wheel gone, its contact losing
		/// its hold for <see cref="TyreDead"/> s) and, if this machine shot it (<paramref name="tell"/>), told to the room, so every machine
		/// bursts it on its body or stand-in (the one with the bodies feels it).
		/// </summary>
		internal void ShootTyre(int wheel, Vector3 at, bool tell)
		{
			if (!Burst(wheel))
			{
				return;
			}
			if (TyreFx != null)
			{
				TyreFx.PlayTireHit(at);
			}
			if (tell)
			{
				Owner?.TyreShot(Car, wheel);
			}
		}

		/// <summary>Tyre <paramref name="wheel"/> burst (hidden, its time set); false if there is no such wheel or it is burst already.</summary>
		internal bool Burst(int wheel)
		{
			bool trailer = wheel >= TrailerTyres;
			int i = trailer ? wheel - TrailerTyres : wheel;
			Transform[] wheels = trailer ? TrailerWheels : TractorWheels;
			if (wheels == null || i < 0 || i >= wheels.Length || wheels[i] == null)
			{
				return false;
			}
			float[] dead = trailer ? (trailerDead ??= new float[wheels.Length]) : (tractorDead ??= new float[wheels.Length]);
			if (dead[i] > 0f)
			{
				return false;
			}
			dead[i] = TyreDead;
			Renderer rd = wheels[i].GetComponent<Renderer>();
			if (rd != null)
			{
				rd.enabled = false;
			}
			return true;
		}

		/// <summary>The burst tyres' time run down, each shown again when it comes back.</summary>
		private void Tyres(float dt)
		{
			Back(tractorDead, TractorWheels, dt);
			Back(trailerDead, TrailerWheels, dt);
		}

		private static void Back(float[] dead, Transform[] wheels, float dt)
		{
			if (dead == null)
			{
				return;
			}
			for (int i = 0; i < dead.Length; i++)
			{
				if (dead[i] <= 0f)
				{
					continue;
				}
				dead[i] -= dt;
				if (dead[i] <= 0f && wheels[i] != null)
				{
					Renderer rd = wheels[i].GetComponent<Renderer>();
					if (rd != null)
					{
						rd.enabled = true;
					}
				}
			}
		}

		/// <summary>The share of a contact's drawn wheels not burst.</summary>
		private static float Held(float[] dead, int[] drawn)
		{
			if (dead == null)
			{
				return 1f;
			}
			int up = 0;
			foreach (int j in drawn)
			{
				up += dead[j] > 0f ? 0 : 1;
			}
			return up / (float)drawn.Length;
		}

		/// <summary>The cab's health: <see cref="CabHealths"/> times the enemy car's <paramref name="carHealth"/>.</summary>
		internal void SetHealth(float carHealth)
		{
			CarHealth = Mathf.Max(1f, carHealth);
			MaxHealth = Health = CabHealths * CarHealth;
		}

		/// <summary>
		/// A hit on the cab (<paramref name="tractor"/>; the trailer takes none, the owner's rule): the speed change its impulse gives the whole
		/// rig, past <see cref="HitFrom"/> damage reckoned in the enemy car's health (a full hit, about 40 mph's change, takes a car's worth: half
		/// the cab). Not the player's car: the game's own crash damage counts for it (<see cref="TruckDamage"/>), as on any enemy car.
		/// </summary>
		internal void Hit(Collision c, bool tractor)
		{
			if (!Alive || c == null || !tractor)
			{
				return;
			}
			CarControllerNew cc = c.collider != null ? c.collider.GetComponentInParent<CarControllerNew>() : null;
			if (cc != null && cc.isPlayer)
			{
				return;
			}
			float mass = Tractor.mass + (Parted ? 0f : Trailer.mass);
			float dv = c.impulse.magnitude / Mathf.Max(1f, mass);
			// Its own speed into something without a body (a wall, a pole) as the hit's.
			if (c.rigidbody == null)
			{
				dv = Mathf.Max(dv, Mathf.Abs(Vector3.Dot(c.relativeVelocity, c.contactCount > 0 ? c.GetContact(0).normal : Vector3.up)) * 0.5f);
			}
			if (dv <= HitFrom)
			{
				return;
			}
			Damage((dv - HitFrom) / (18f * 3.3f - HitFrom) * CarHealth);
		}

		internal void Damage(float amount)
		{
			if (!Alive || amount <= 0f)
			{
				return;
			}
			if (Remote)
			{
				// Another machine has its bodies: the hit goes there, and the smoke or the wreck comes back in its states.
				Owner?.RemoteHit(Car, RemoteFrom, amount);
				return;
			}
			Health -= amount;
			if (Health > 0f)
			{
				// The engine smokes from the first hit, as a car does, thicker as the cab is hurt.
				smoking = true;
				EngineSmoke();
				return;
			}
			Wreck();
		}

		/// <summary>The engine's smoke on, from half its copied rate when just hurt to twice it near a wreck.</summary>
		private void EngineSmoke()
		{
			if (Smoke == null)
			{
				return;
			}
			ParticleSystem.EmissionModule e = Smoke.emission;
			e.enabled = true;
			if (SmokeRate > 0f)
			{
				float hurt = 1f - Mathf.Clamp01(Health / Mathf.Max(1f, MaxHealth));
				e.rateOverTimeMultiplier = SmokeRate * (0.5f + 1.5f * hurt);
			}
		}

		/// <summary>The trailer torn loose at the pin: out of the day, both halves lying where they end up.</summary>
		private void OnJointBreak(float force)
		{
			Parted = true;
			Joint = null;
			Mod.Info("Traffic: truck " + Car + "'s trailer torn loose (" + (force / Mathf.Max(1f, (Tractor.mass + Trailer.mass) * G)).ToString("0.0") + " times its weight)");
			Owner?.TruckWrecked(this);
		}

		private void Wreck()
		{
			Alive = false;
			if (Enemy != null)
			{
				Enemy.alive = false;
			}
			if (Fire != null)
			{
				ParticleSystem.EmissionModule e = Fire.emission;
				e.enabled = true;
			}
			if (Smoke != null)
			{
				ParticleSystem.EmissionModule e = Smoke.emission;
				e.enabled = true;
			}
			if (SmallBang != null)
			{
				Instantiate(SmallBang, Tractor.transform.TransformPoint(new Vector3(0f, 2f, 3f) * TruckMesh.Scale), Quaternion.identity);
			}
			if (DestroySound != null)
			{
				SoundController.PlaySoundAtPosition(DestroySound, Tractor.position, 1f, 25f, 500f);
			}
			if (Headlight != null)
			{
				Headlight.enabled = false;
			}
			Mod.Info("Traffic: truck " + Car + " wrecked");
			Owner?.TruckWrecked(this);
			StartCoroutine(Explode());
		}

		private IEnumerator Explode()
		{
			yield return new WaitForSeconds(ExplodeAfter);
			try
			{
				if (BigBang != null)
				{
					Instantiate(BigBang, Tractor.transform.TransformPoint(new Vector3(0f, 2f, 3f) * TruckMesh.Scale), Quaternion.identity);
				}
				if (ExplodedSounds != null && ExplodedSounds.Length > 0)
				{
					SoundController.PlayRandomSoundAtPosition(ExplodedSounds, Tractor.position, 1f, 25f, 500f);
				}
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("A truck's explosion failed: " + e.Message);
			}
			// The burnt-out rig stays (a wreck in the road) until the player is past sight: TrafficCars takes it away.
			if (Fire != null)
			{
				ParticleSystem.EmissionModule e = Fire.emission;
				e.enabled = false;
			}
		}
	}

	/// <summary>Hands each body's collisions to its <see cref="TruckBody"/> (the trailer's rigidbody is on an object of its own).</summary>
	internal sealed class TruckPart : MonoBehaviour
	{
		internal TruckBody Truck;
		/// <summary>The cab (the only part that takes damage), not the trailer.</summary>
		internal bool Tractor;

		private void OnCollisionEnter(Collision c)
		{
			if (Truck != null && c.rigidbody != Truck.Tractor && c.rigidbody != Truck.Trailer)
			{
				Truck.Hit(c, Tractor);
			}
		}
	}
}
