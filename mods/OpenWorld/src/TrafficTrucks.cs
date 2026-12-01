using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// Part of <see cref="TrafficCars"/>: the tractor trailers drawn (the owner, 2026-12-01: "tractor trailers on the highway"). The simulation
	/// drives each as one long car (<see cref="Traffic.TruckLength"/>) and gives its pose as a car's: the point a car's half length behind
	/// its nose, on its line. The rig hangs off that point as a real one follows its steered front axle: the tractor's drive tandem trails
	/// it at its distance, the kingpin rides just ahead of the tandem, and the trailer's tandem trails the kingpin (each axle moving only along
	/// its own way, a tractrix), so the trailer cuts inside a bend and swings round behind a swerve. The tractor stands on the ground under its
	/// front axle and its tandem, the trailer on the kingpin and the ground under its tandem. Two kinematic boxes on the Enemy layer, a wall
	/// to hit, as a drawn car's is. Drawing only: floats, each machine its own.
	/// </summary>
	internal sealed partial class TrafficCars
	{
		/// <summary>A tractor trailer being drawn.</summary>
		private sealed class Rig
		{
			public GameObject Go;
			public Transform Tractor, Trailer;
			public Transform[] TractorWheels, TrailerWheels;
			public bool[] Steers;
			public Light Light;
			public int Car = -1;
			public bool Seen;
			/// <summary>How it hangs off its pose point (<see cref="TruckRig"/>).</summary>
			public TruckRig K;
			public float Spin;
			public int LampsOn = -1;
			/// <summary>The livery it is painted in (<see cref="TruckMesh.LiveryOf"/>), -1 for none yet: a pooled rig is repainted for its next truck.</summary>
			public int Livery = -1;
		}

		/// <summary>The front axle ahead of the drive tandem (the wheelbase to the tandem's middle).</summary>
		private static float TruckBase => TruckModel.TractorWheels[1] * TruckMesh.Scale;

		private readonly Dictionary<int, Rig> rigs = new Dictionary<int, Rig>();
		/// <summary>The trucks drawn this frame (for the overlay), whether the first has been logged, whether drawing them failed.</summary>
		private int trucksDrawn;
		private bool truckLogged, trucksFailed;
		private readonly Stack<Rig> rigSpare = new Stack<Rig>();
		private readonly List<int> rigsGone = new List<int>();
		private Shader truckShader;
		private WorldAssets truckAssets;
		private Material truckMaterial;
		/// <summary>Each livery's material, made the first time a truck wears it (<see cref="TruckMesh.Liveries"/>).</summary>
		private readonly Material[] truckLiveries = new Material[TruckMesh.Liveries.Length];

		/// <summary>Draws tractor trailer <paramref name="c"/> where the traffic has it; false if it is not to be seen.</summary>
		private bool DrawTruck(int c, double now, double cx, double cz, bool lights, ref int lit)
		{
			if (!rigs.TryGetValue(c, out Rig r))
			{
				r = rigSpare.Count > 0 ? rigSpare.Pop() : MakeRig();
				if (r == null)
				{
					return false;
				}
				r.Car = c;
				r.K.Set = false;
				rigs[c] = r;
				int livery = TruckMesh.LiveryOf(c);
				if (r.Livery != livery)
				{
					Paint(r.Go, livery);
					r.Livery = livery;
				}
			}
			r.Seen = true;
			if (truckBodies.TryGetValue(c, out TruckBody body) || (remoteTrucks.TryGetValue(c, out body) && body != null))
			{
				// A physics truck, or another machine's played back here: its bodies are drawn, the rig hidden (its boxes with it) until
				// they are let go.
				if (r.Go.activeSelf)
				{
					r.Go.SetActive(false);
				}
				trucksDrawn++;
				bool beam = lights && lit < MostLit && body != null && body.Alive && !body.Loose && body.Headlight != null && (!body.Remote || body.Play.Count == 0 || !body.Play.Newest.Loose);
				lit += beam ? 1 : 0;
				if (body != null && body.Headlight != null && body.Headlight.enabled != beam)
				{
					body.Headlight.enabled = beam;
				}
				drawnMoving++;
				return true;
			}
			byte kind = live.Pose(c, now, out double x, out double z, out double hx, out double hz, out double y);
			if (kind != TrafficLive.Driving)
			{
				r.K.Set = false;
				r.Go.SetActive(false);
				return false;
			}
			Dodged(ref x, ref z, ref hx, ref hz);
			double hl = Math.Sqrt(hx * hx + hz * hz);
			if (hl < 1e-6)
			{
				return false;
			}
			hx /= hl;
			hz /= hl;
			r.K.Step(x, z, hx, hz);
			double dx = r.K.Dx, dz = r.K.Dz, tx = r.K.Ex, tz = r.K.Ez, moved = r.K.Moved;
			float trail = (float)TruckRig.TrailerBase;
			// The tractor on the ground under its front axle and its tandem, pitched to them.
			double refY = double.IsNaN(y) ? WorldGen.Height(x, z) : y;
			float top = (float)Math.Max(refY, WorldGen.Height(x, z)) + 8f;
			Vector3 fwd = new Vector3((float)dx, 0f, (float)dz);
			Vector3 rear = Origin.Local(r.K.Rx, (float)refY, r.K.Rz), front = rear + fwd * TruckBase;
			bool hr = Ground(rear, top, out float yr), hf = Ground(front, top, out float yf);
			if (!hr && !hf)
			{
				r.Go.SetActive(false);
				return false;
			}
			yr = hr ? yr : yf;
			yf = hf ? yf : yr;
			// The steer axle a wheelbase ahead of the tandem, "behind" by minus that.
			Quaternion turn = Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler((float)TruckRig.Tilt(yr, yf, -TruckBase), 0f, 0f);
			r.Tractor.SetPositionAndRotation(new Vector3(rear.x, yr, rear.z), turn);

			// The trailer from the fifth wheel (its origin coupled at the tractor's kingpin) to the ground under its tandem.
			Vector3 king = r.Tractor.TransformPoint(TruckMesh.Kingpin);
			Vector3 back = new Vector3((float)tx, 0f, (float)tz);
			Vector3 axle = king - back * trail;
			float ya = Ground(new Vector3(axle.x, 0f, axle.z), top, out float yt) ? yt : yr;
			r.Trailer.SetPositionAndRotation(king, Quaternion.LookRotation(back, Vector3.up) * Quaternion.Euler((float)TruckRig.Tilt(king.y, ya, trail), 0f, 0f));

			// The front wheels steered toward the way the pose point goes, the wheels turned by the distance driven.
			float steer = Mathf.Clamp(Mathf.Atan2((float)(dx * hz - dz * hx), (float)(dx * hx + dz * hz)) * Mathf.Rad2Deg, -35f, 35f);
			if (moved < 5.0 + 80.0 * Time.deltaTime)
			{
				r.Spin = Mathf.Repeat(r.Spin + (float)moved / (TruckModel.TyreRadius * TruckMesh.Scale) * Mathf.Rad2Deg, 360f);
			}
			for (int k = 0; k < r.TractorWheels.Length; k++)
			{
				r.TractorWheels[k].localRotation = Quaternion.Euler(0f, r.Steers[k] ? -steer : 0f, 0f) * Quaternion.Euler(r.Spin, 0f, 0f);
			}
			foreach (Transform w in r.TrailerWheels)
			{
				w.localRotation = Quaternion.Euler(r.Spin, 0f, 0f);
			}
			if (!r.Go.activeSelf)
			{
				r.Go.SetActive(true);
			}
			trucksDrawn++;
			if (!truckLogged)
			{
				truckLogged = true;
				Mod.Log.LogInfo("Traffic: the first truck drawn (car " + c + ") at " + x.ToString("0") + ", " + z.ToString("0"));
			}
			bool on = lights && r.Light != null && lit < MostLit;
			lit += on ? 1 : 0;
			if (r.Light != null && r.Light.enabled != on)
			{
				r.Light.enabled = on;
			}
			drawnMoving++;
			return true;
		}

		/// <summary>The rigs no longer chosen go back to the pool.</summary>
		private void TrucksGone()
		{
			rigsGone.Clear();
			foreach (KeyValuePair<int, Rig> kv in rigs)
			{
				if (!kv.Value.Seen)
				{
					rigsGone.Add(kv.Key);
				}
				kv.Value.Seen = false;
			}
			foreach (int c in rigsGone)
			{
				GiveRig(rigs[c]);
				rigs.Remove(c);
			}
		}

		private void GiveRig(Rig r)
		{
			r.Go.SetActive(false);
			if (r.Light != null)
			{
				r.Light.enabled = false;
			}
			r.Car = -1;
			rigSpare.Push(r);
		}

		private void ClearTrucks()
		{
			foreach (Rig r in rigs.Values)
			{
				GiveRig(r);
			}
			rigs.Clear();
		}

		/// <summary>A new rig: the tractor and trailer from <see cref="TruckMesh"/>, each with its wheels and a kinematic box on the Enemy layer; a headlight.</summary>
		private Rig MakeRig()
		{
			if (truckMaterial == null)
			{
				if (truckShader == null)
				{
					return null;
				}
				truckMaterial = TruckMesh.Material(truckShader);
				truckAssets?.Add(truckMaterial);
			}
			GameObject go = new GameObject("Traffic truck") { layer = layer };
			go.SetActive(false);
			go.transform.SetParent(transform, false);
			float s = TruckMesh.Scale;
			Transform tractor = Holder(go.transform, "Tractor");
			Transform trailer = Holder(go.transform, "Trailer");
			Part(tractor, "Body", TruckMesh.Tractor);
			Part(trailer, "Body", TruckMesh.Trailer);
			Box(tractor.gameObject, new Vector3(0f, 2.15f, (TruckModel.TractorEnds[0] + TruckModel.TractorEnds[1]) / 2f) * s,
				new Vector3(2f * TruckModel.HalfWidth, 3.5f, TruckModel.TractorEnds[1] - TruckModel.TractorEnds[0]) * s);
			Box(trailer.gameObject, new Vector3(0f, 2.55f, (TruckModel.TrailerEnds[0] + TruckModel.TrailerEnds[1]) / 2f) * s,
				new Vector3(2f * TruckModel.HalfWidth, 3.1f, TruckModel.TrailerEnds[1] - TruckModel.TrailerEnds[0]) * s);
			int n = TruckModel.TractorWheels.Length / 3, m = TruckModel.TrailerWheels.Length / 3;
			Rig r = new Rig { Go = go, Tractor = tractor, Trailer = trailer, TractorWheels = new Transform[n], TrailerWheels = new Transform[m], Steers = new bool[n] };
			for (int i = 0; i < n; i++)
			{
				r.TractorWheels[i] = Part(tractor, "Wheel" + i, TruckMesh.Wheel);
				r.TractorWheels[i].localPosition = TruckMesh.WheelAt(TruckModel.TractorWheels, i, out r.Steers[i]);
			}
			for (int i = 0; i < m; i++)
			{
				r.TrailerWheels[i] = Part(trailer, "Wheel" + i, TruckMesh.Wheel);
				r.TrailerWheels[i].localPosition = TruckMesh.WheelAt(TruckModel.TrailerWheels, i, out bool _);
			}
			r.Light = TruckLamp(tractor);
			return r;
		}

		/// <summary>The tractor's headlight (the enemy car's lamp copied), off until it is lit.</summary>
		private Light TruckLamp(Transform tractor)
		{
			if (lightTemplate == null)
			{
				return null;
			}
			GameObject lamp = new GameObject("Headlight");
			lamp.transform.SetParent(tractor, false);
			lamp.transform.localPosition = new Vector3(0f, 1.0f, TruckModel.TractorEnds[1] + 0.1f) * TruckMesh.Scale;
			lamp.transform.localRotation = Quaternion.Euler(8f, 0f, 0f);
			Light light = lamp.AddComponent<Light>();
			light.type = lightTemplate.type;
			light.range = lightTemplate.range;
			light.spotAngle = lightTemplate.spotAngle;
			light.innerSpotAngle = lightTemplate.innerSpotAngle;
			light.intensity = lightTemplate.intensity;
			light.color = lightTemplate.color;
			light.shadows = LightShadows.None;
			light.enabled = false;
			return light;
		}

		/// <summary>An object on the Enemy layer for a part's box (the game's cars keep only their colliders there).</summary>
		private Transform Holder(Transform parent, string name)
		{
			GameObject go = new GameObject(name) { layer = layer };
			go.transform.SetParent(parent, false);
			return go.transform;
		}

		/// <summary>
		/// A mesh on the Default layer, as the enemy car's meshes are: the cameras don't draw the Enemy layer (on it, the first build's trucks
		/// drove the highway unseen, their boxes invisible walls).
		/// </summary>
		private Transform Part(Transform parent, string name, Mesh mesh)
		{
			GameObject go = new GameObject(name) { layer = 0 };
			go.transform.SetParent(parent, false);
			go.AddComponent<MeshFilter>().sharedMesh = mesh;
			go.AddComponent<MeshRenderer>().sharedMaterial = truckMaterial;
			return go.transform;
		}

		/// <summary>Livery <paramref name="livery"/>'s material, made the first time it is worn (null with no shader yet).</summary>
		private Material TruckLivery(int livery)
		{
			if (truckLiveries[livery] == null && truckShader != null)
			{
				truckLiveries[livery] = livery == 0 && truckMaterial != null ? truckMaterial : TruckMesh.Material(truckShader, livery);
				if (truckLiveries[livery] != truckMaterial)
				{
					truckAssets?.Add(truckLiveries[livery]);
				}
			}
			return truckLiveries[livery];
		}

		/// <summary>Every mesh of a truck's object (a rig, a physics truck's tractor or trailer) in livery <paramref name="livery"/>.</summary>
		private void Paint(GameObject go, int livery)
		{
			Material m = TruckLivery(livery);
			if (go == null || m == null)
			{
				return;
			}
			foreach (MeshRenderer r in go.GetComponentsInChildren<MeshRenderer>(true))
			{
				r.sharedMaterial = m;
			}
		}

		/// <summary>A physics truck or stand-in painted in its car's livery.</summary>
		private void Paint(TruckBody b, int car)
		{
			if (b != null && b.Tractor != null && b.Trailer != null)
			{
				int livery = TruckMesh.LiveryOf(car);
				Paint(b.Tractor.gameObject, livery);
				Paint(b.Trailer.gameObject, livery);
			}
		}

		/// <summary>A kinematic box (a wall to hit, as a drawn car's).</summary>
		private static void Box(GameObject go, Vector3 centre, Vector3 size)
		{
			BoxCollider b = go.AddComponent<BoxCollider>();
			b.center = centre;
			b.size = size;
			Rigidbody rb = go.AddComponent<Rigidbody>();
			rb.isKinematic = true;
			rb.useGravity = false;
			rb.interpolation = RigidbodyInterpolation.None;
		}

		/// <summary>The truck's parts as the deer see them: tractor and trailer, each a mover with its middle, heading and half length.</summary>
		private void TrucksNear(double x, double z, double reach, List<Mover> into)
		{
			foreach (KeyValuePair<int, TruckBody> kv in truckBodies)
			{
				TruckBody b = kv.Value;
				if (b == null || b.Tractor == null || b.Trailer == null)
				{
					continue;
				}
				AddPart(kv.Key, b.Tractor.transform, (TruckModel.TractorEnds[0] + TruckModel.TractorEnds[1]) * 0.5f, (TruckModel.TractorEnds[1] - TruckModel.TractorEnds[0]) * 0.5f, x, z, reach, into, b.Tractor);
				AddPart(kv.Key, b.Trailer.transform, (TruckModel.TrailerEnds[0] + TruckModel.TrailerEnds[1]) * 0.5f, (TruckModel.TrailerEnds[1] - TruckModel.TrailerEnds[0]) * 0.5f, x, z, reach, into, b.Trailer);
			}
			foreach (KeyValuePair<int, TruckBody> kv in remoteTrucks)
			{
				TruckBody b = kv.Value;
				if (b == null || b.Tractor == null || b.Trailer == null)
				{
					continue;
				}
				// Kinematic: their velocities from the states played back.
				Vector3 vt = b.Play.Count > 0 ? new Vector3(b.Play.Newest.Vx, 0f, b.Play.Newest.Vz) : Vector3.zero;
				Vector3 vr = b.PlayTrailer.Count > 0 ? new Vector3(b.PlayTrailer.Newest.Vx, 0f, b.PlayTrailer.Newest.Vz) : vt;
				AddPart(kv.Key, b.Tractor.transform, (TruckModel.TractorEnds[0] + TruckModel.TractorEnds[1]) * 0.5f, (TruckModel.TractorEnds[1] - TruckModel.TractorEnds[0]) * 0.5f, x, z, reach, into, null, vt);
				AddPart(kv.Key, b.Trailer.transform, (TruckModel.TrailerEnds[0] + TruckModel.TrailerEnds[1]) * 0.5f, (TruckModel.TrailerEnds[1] - TruckModel.TrailerEnds[0]) * 0.5f, x, z, reach, into, null, vr);
			}
			foreach (KeyValuePair<int, Rig> kv in rigs)
			{
				Rig r = kv.Value;
				if (!r.Go.activeSelf || !r.K.Set)
				{
					continue;
				}
				AddPart(kv.Key, r.Tractor, (TruckModel.TractorEnds[0] + TruckModel.TractorEnds[1]) * 0.5f, (TruckModel.TractorEnds[1] - TruckModel.TractorEnds[0]) * 0.5f, x, z, reach, into);
				AddPart(kv.Key, r.Trailer, (TruckModel.TrailerEnds[0] + TruckModel.TrailerEnds[1]) * 0.5f, (TruckModel.TrailerEnds[1] - TruckModel.TrailerEnds[0]) * 0.5f, x, z, reach, into);
			}
		}

		private void AddPart(int c, Transform t, float midZ, float halfZ, double x, double z, double reach, List<Mover> into, Rigidbody rb = null, Vector3? vel = null)
		{
			Vector3 mid = t.TransformPoint(new Vector3(0f, 0f, midZ * TruckMesh.Scale));
			Origin.World(mid, out double mx, out double mz);
			double ex = mx - x, ez = mz - z;
			if (ex * ex + ez * ez > reach * reach)
			{
				return;
			}
			Vector3 f = t.forward;
			float fl = Mathf.Sqrt(f.x * f.x + f.z * f.z);
			Mover m = new Mover { Car = c, X = mx, Z = mz, Hx = fl > 1e-4f ? f.x / fl : 0.0, Hz = fl > 1e-4f ? f.z / fl : 1.0, HalfLong = halfZ * TruckMesh.Scale, HalfWide = TruckModel.HalfWidth * TruckMesh.Scale };
			if (rb != null)
			{
				Vector3 v = rb.GetPointVelocity(mid);
				m.Vx = v.x;
				m.Vz = v.z;
				m.Rb = rb;
				into.Add(m);
				return;
			}
			if (vel.HasValue)
			{
				m.Vx = vel.Value.x;
				m.Vz = vel.Value.z;
				into.Add(m);
				return;
			}
			// Its velocity from the pose a quarter second back, as a drawn car's.
			if (live.Pose(c, drawNow, out double px, out double pz, out double _, out double _, out double _) == TrafficLive.Driving
				&& live.Pose(c, drawNow - 0.25, out double bx, out double bz, out double _, out double _, out double _) == TrafficLive.Driving)
			{
				m.Vx = (px - bx) / 0.25;
				m.Vz = (pz - bz) / 0.25;
			}
			into.Add(m);
		}

		// ---- physics trucks ------------------------------------------------------------------------------------------------------

		/// <summary>At most this many physics trucks at once (each two heavy bodies on ten raycast wheels).</summary>
		private const int MostTrucks = 4;
		/// <summary>The game's car's mass taken as an everyday car's (kg): the trucks' masses are real ones in its scale.</summary>
		private const float CarKg = 1400f;

		private readonly Dictionary<int, TruckBody> truckBodies = new Dictionary<int, TruckBody>();
		private readonly List<TruckBody> looseTrucks = new List<TruckBody>();
		private readonly List<int> trucksLetGo = new List<int>();
		private readonly List<(float d, int car)> truckCandidates = new List<(float, int)>();
		private float nextTruckTake;
		private int madeTrucks, wreckedTrucks;

		/// <summary>The physics trucks read into their agents, and the loose ones (out of their day) given to the drivers as bodies in the road.</summary>
		private void ReadTrucks(double now)
		{
			foreach (TruckBody b in looseTrucks)
			{
				if (b == null || b.Tractor == null)
				{
					continue;
				}
				Micro.Body tractor = b.TractorBody(), trailer = b.TrailerBody();
				if (live.AnyPlayerWithin(tractor.X, tractor.Z, LooseGone))
				{
					live.OtherBodies.Add(tractor);
					live.OtherBodies.Add(trailer);
				}
			}
			foreach (KeyValuePair<int, TruckBody> kv in truckBodies)
			{
				if (kv.Value != null && kv.Value.Tractor != null)
				{
					live.Read(kv.Key, kv.Value.Reading(now - Meso.Step));
				}
			}
		}

		/// <summary>
		/// After the step: each physics truck given its way ahead and the driver's acceleration, or let go (its agent out of the micro, the player
		/// far off, its way into the wrap's tunnel) to its drawn rig, or loose if out of its day; loose trucks taken away past sight; the nearest
		/// drawn trucks made physics trucks (in a room, only by the machine whose player is nearest; another machine's are stand-ins here).
		/// </summary>
		private void TruckBodies(double now, double cx, double cz, bool show)
		{
			trucksLetGo.Clear();
			foreach (KeyValuePair<int, TruckBody> kv in truckBodies)
			{
				int c = kv.Key;
				TruckBody b = kv.Value;
				if (b == null || b.Tractor == null || b.Trailer == null)
				{
					trucksLetGo.Add(c);
					if (live.Mi.Agents[c] != null && live.DrivenHere(c))
					{
						live.LoseMicro(c);
					}
					continue;
				}
				Micro.Agent a = live.Mi.Agents[c];
				Meso.Vehicle v = live.M.Cars[c];
				Micro.Reading r = b.Reading(now);
				if (a == null || !live.DrivenHere(c))
				{
					trucksLetGo.Add(c);
					if (v.Mode == Meso.Mode.Gone || !b.Alive || b.Parted)
					{
						b.Loosen();
						looseTrucks.Add(b);
						Mod.Info("Traffic: truck " + c + " left its day (" + (!b.Alive ? "wrecked" : b.Parted ? "its trailer torn off" : b.Tractor.transform.up.y <= 0.5f ? "on its side" : "stuck off its line") + ") at " + r.X.ToString("0") + ", " + r.Z.ToString("0"));
					}
					else if (a != null && room != null && OtherWithBody(c) != 0UL && show)
					{
						// Handed on to a player nearer it, or its take lost to another machine's in the same step: a stand-in here from now
						// on, in place, carrying on as it was going until that machine's states come.
						ulong to = OtherWithBody(c);
						b.ToRemote(to);
						remoteTrucks[c] = b;
						handedOut++;
						Mod.Info("Traffic: truck " + c + " driven by " + EventLink.Name(to) + " from now on: a stand-in here");
					}
					else
					{
						TruckBack(c, b);
					}
					continue;
				}
				double dx = r.X - cx, dz = r.Z - cz;
				int n = live.Mi.WayAhead(c, 6.0, b.WayX, b.WayZ, out bool jump);
				DodgeWay(b.WayX, b.WayZ, n);
				if (!show || jump || dx * dx + dz * dz > (double)PhysicsFar * PhysicsFar)
				{
					live.GiveBody(c, r.X, r.Z);
					TruckBack(c, b);
					trucksLetGo.Add(c);
					continue;
				}
				b.Ways = n;
				b.Want = (float)a.A;
				bool astray = live.Mi.IsAstray(c, out double off);
				if (astray != b.Astray)
				{
					Mod.Info("Traffic: truck " + c + (astray ? " knocked off its line, finding its way back" : " back on its line") + " at " + r.X.ToString("0") + ", " + r.Z.ToString("0"));
				}
				b.Astray = astray;
				b.Off = off;
				if (room != null && b.Alive && !live.Handing(c))
				{
					// A player clearly nearer it drives it from the next step (only they have the ground loaded under it), as a car is handed.
					ulong to = live.HandTo(c, r.X, r.Z);
					if (to != 0UL)
					{
						live.HandBody(c, to);
						Mod.Info("Traffic: truck " + c + " handed to " + EventLink.Name(to) + " (nearer to it)");
					}
				}
			}
			foreach (int c in trucksLetGo)
			{
				truckBodies.Remove(c);
			}
			for (int i = looseTrucks.Count - 1; i >= 0; i--)
			{
				TruckBody b = looseTrucks[i];
				if (b == null || b.Tractor == null)
				{
					looseTrucks.RemoveAt(i);
					continue;
				}
				Origin.World(b.Tractor.position, out double x, out double z);
				if (!show || !live.AnyPlayerWithin(x, z, LooseGone))
				{
					DestroyTruck(b);
					looseTrucks.RemoveAt(i);
				}
			}
			if (show && MostPhysics > 0 && Time.time >= nextTruckTake && truckBodies.Count < MostTrucks)
			{
				nextTruckTake = Time.time + TakeEvery;
				TakeTrucks(now, cx, cz);
			}
		}

		/// <summary>The nearest drawn trucks within reach made physics trucks, each where and as fast as it is drawn.</summary>
		private void TakeTrucks(double now, double cx, double cz)
		{
			truckCandidates.Clear();
			foreach (KeyValuePair<int, Rig> kv in rigs)
			{
				int c = kv.Key;
				Rig rig = kv.Value;
				if (!rig.Go.activeSelf || !rig.K.Set || truckBodies.ContainsKey(c) || remoteTrucks.ContainsKey(c) || live.Taking(c))
				{
					continue;
				}
				Micro.Agent a = live.Mi.Agents[c];
				if (a == null || a.Driven || live.Giving(c) || (a.Conn >= 0 && Lanes.Connectors[a.Conn].Turn == Lanes.Jump))
				{
					continue;
				}
				double dx = rig.K.Px - cx, dz = rig.K.Pz - cz, d2 = dx * dx + dz * dz;
				if (d2 < (double)PhysicsNear * PhysicsNear && live.NearestHere(rig.K.Px, rig.K.Pz))
				{
					truckCandidates.Add(((float)Math.Sqrt(d2), c));
				}
			}
			truckCandidates.Sort((p, q) => p.d != q.d ? p.d.CompareTo(q.d) : p.car.CompareTo(q.car));
			foreach ((float _, int c) in truckCandidates)
			{
				if (truckBodies.Count >= MostTrucks)
				{
					break;
				}
				Rig rig = rigs[c];
				TruckBody b = MakeTruckBody();
				if (b == null)
				{
					return;
				}
				Micro.Agent a = live.Mi.Agents[c];
				// Put down where the rig is drawn (each body on its springs at rest: its origin on the ground, as the model has it).
				b.Place(rig.Tractor.position, rig.Tractor.rotation, rig.Trailer.position, rig.Trailer.rotation, (float)a.V);
				b.Car = c;
				Paint(b, c);
				int n = live.Mi.WayAhead(c, 6.0, b.WayX, b.WayZ, out bool _);
				b.Ways = n;
				b.Want = (float)a.A;
				live.TakeBody(c, b.Reading(now - Meso.Step));
				rig.Go.SetActive(false);
				truckBodies[c] = b;
				madeTrucks++;
				Mod.Info("Traffic: truck " + c + " made a physics truck at " + rig.K.Px.ToString("0") + ", " + rig.K.Pz.ToString("0") + " (" + (a.V / 3.3 * 3.6).ToString("0") + " km/h)");
			}
		}

		/// <summary>A physics truck let go: its drawn rig takes over from where its bodies are (no jump), and the bodies go.</summary>
		private void TruckBack(int c, TruckBody b)
		{
			if (rigs.TryGetValue(c, out Rig r) && b.Tractor != null && b.Trailer != null)
			{
				Vector3 p = b.Tractor.transform.TransformPoint(TruckBody.PosePoint);
				Origin.World(p, out r.K.Px, out r.K.Pz);
				Origin.World(b.Tractor.position, out r.K.Rx, out r.K.Rz);
				Origin.World(b.Trailer.transform.TransformPoint(new Vector3(0f, 0f, -(float)TruckRig.TrailerBase)), out r.K.Tx, out r.K.Tz);
				r.K.Set = true;
			}
			DestroyTruck(b);
		}

		private static void DestroyTruck(TruckBody b)
		{
			if (b == null)
			{
				return;
			}
			if (b.Trailer != null)
			{
				Destroy(b.Trailer.gameObject);
			}
			Destroy(b.gameObject);
		}

		/// <summary>A physics truck wrecked or torn apart: out of the day at once.</summary>
		internal void TruckWrecked(TruckBody b)
		{
			wreckedTrucks++;
			if (live != null && b.Car >= 0 && truckBodies.TryGetValue(b.Car, out TruckBody mine) && mine == b && live.Mi.Agents[b.Car] != null && !live.Losing(b.Car))
			{
				live.LoseMicro(b.Car);
			}
		}

		/// <summary>Every physics truck let go to its rig and every loose one gone (the traffic switched off or stopped).</summary>
		private void ClearTruckPhysics()
		{
			foreach (KeyValuePair<int, TruckBody> kv in truckBodies)
			{
				TruckBody b = kv.Value;
				if (b == null || b.Tractor == null)
				{
					continue;
				}
				if (live != null)
				{
					Micro.Reading r = b.Reading(0.0);
					live.GiveBody(kv.Key, r.X, r.Z);
				}
				TruckBack(kv.Key, b);
			}
			truckBodies.Clear();
			foreach (TruckBody b in looseTrucks)
			{
				DestroyTruck(b);
			}
			looseTrucks.Clear();
		}

		/// <summary>For the overlay.</summary>
		private string TruckStatus()
		{
			return madeTrucks == 0 && truckBodies.Count == 0 && remoteTrucks.Count == 0 ? "" : "; trucks " + truckBodies.Count + "/" + MostTrucks + " (made " + madeTrucks + ", " + looseTrucks.Count + " loose, " + wreckedTrucks + " wrecked"
				+ (room != null ? ", " + remoteTrucks.Count + " stand-ins" : "") + ")";
		}

		// ---- in a room: stand-ins ------------------------------------------------------------------------------------------------

		/// <summary>The most truck stand-ins at once (each two kinematic bodies with the rig's meshes).</summary>
		private const int MostTruckStandIns = 6;

		/// <summary>Stand-ins of the trucks whose bodies other machines have, and wrecks left burning there until the player is past sight.</summary>
		private readonly Dictionary<int, TruckBody> remoteTrucks = new Dictionary<int, TruckBody>();
		private readonly List<TruckBody> remoteTruckWrecks = new List<TruckBody>();
		private readonly List<int> remoteTrucksDone = new List<int>();

		/// <summary>This machine's own bodies of truck <paramref name="car"/> (driven or loose), or null.</summary>
		private TruckBody OwnTruck(int car)
		{
			if (truckBodies.TryGetValue(car, out TruckBody b) && b != null && b.Tractor != null)
			{
				return b;
			}
			foreach (TruckBody l in looseTrucks)
			{
				if (l != null && l.Tractor != null && l.Car == car)
				{
					return l;
				}
			}
			return null;
		}

		/// <summary>This machine's trucks' states into the states going out: two each, the tractor's and the trailer's (<see cref="TrafficRoom.FlagTrailer"/>).</summary>
		private void TruckStates()
		{
			foreach (KeyValuePair<int, TruckBody> kv in truckBodies)
			{
				AddTruckState(kv.Key, kv.Value, false);
			}
			foreach (TruckBody b in looseTrucks)
			{
				// Only while the simulation has it lying loose here (a car back in a later day is another body's).
				if (b != null && b.Car >= 0 && live.LooseBy(b.Car) == live.Local)
				{
					AddTruckState(b.Car, b, true);
				}
			}
		}

		private void AddTruckState(int car, TruckBody b, bool loose)
		{
			if (b == null || b.Remote || b.Tractor == null || b.Trailer == null)
			{
				return;
			}
			Origin.World(b.Tractor.position, out double x, out double z);
			if (!live.OtherPlayerWithin(x, z, TrafficRoom.StatesNear))
			{
				return;
			}
			byte flags = (byte)((b.Alive ? TrafficRoom.FlagAlive : 0) | (b.Smoking ? TrafficRoom.FlagHurt : 0) | (loose || b.Loose ? TrafficRoom.FlagLoose : 0));
			// Health as a share of the cab's (states carry 0 to 100).
			float share = 100f * b.Health / Mathf.Max(1f, b.MaxHealth);
			outStates.Add(BodyState(car, b.Tractor, share, flags));
			outStates.Add(BodyState(car, b.Trailer, share, (byte)(flags | TrafficRoom.FlagTrailer)));
		}

		private static TrafficRoom.State BodyState(int car, Rigidbody rb, float health, byte flags)
		{
			Vector3 p = rb.position;
			Origin.World(p, out double x, out double z);
			Quaternion q = rb.rotation;
			Vector3 v = rb.isKinematic ? Vector3.zero : rb.linearVelocity;
			return new TrafficRoom.State { Car = car, X = (float)x, Y = p.y, Z = (float)z, Qx = q.x, Qy = q.y, Qz = q.z, Qw = q.w, Vx = v.x, Vy = v.y, Vz = v.z, Health = Mathf.Clamp(health, 0f, 100f), Flags = flags };
		}

		/// <summary>
		/// A truck body's state from machine <paramref name="from"/>: into its stand-in (one made from a tractor's state, within <see
		/// cref="StandInNear"/> and while there are fewer than <see cref="MostTruckStandIns"/>), if that machine has the truck's bodies as
		/// this machine's simulation has it.
		/// </summary>
		private void TruckCame(ulong from, TrafficRoom.State s)
		{
			int c = s.Car;
			if (!live.HasBodyOf(c, from) || OwnTruck(c) != null)
			{
				return;
			}
			if (!remoteTrucks.TryGetValue(c, out TruckBody b) || b == null || b.Tractor == null || b.Trailer == null)
			{
				remoteTrucks.Remove(c);
				if (s.Trailer || (!s.Alive && burntOut.Contains(c)))
				{
					return;
				}
				double dx = s.X - live.PlayerX, dz = s.Z - live.PlayerZ;
				if (!Mod.ShowTraffic.Value || trucksFailed || physicsFailed || remoteTrucks.Count >= MostTruckStandIns || dx * dx + dz * dz > StandInNear * StandInNear)
				{
					return;
				}
				b = MakeTruckBody();
				if (b == null)
				{
					return;
				}
				b.BeginRemote(c, from);
				Paint(b, c);
				// The trailer hung on the tractor's kingpin, straight behind, until its own state comes.
				Vector3 at = Origin.Local(s.X, s.Y, s.Z);
				Quaternion q = new Quaternion(s.Qx, s.Qy, s.Qz, s.Qw);
				b.Place(at, q, at + q * TruckMesh.Kingpin, q, 0f);
				remoteTrucks[c] = b;
				standInsMade++;
				if (rigs.TryGetValue(c, out Rig rig))
				{
					rig.Go.SetActive(false);
				}
				Mod.Info("Traffic: truck " + c + "'s bodies are " + EventLink.Name(from) + "'s: a stand-in here (" + remoteTrucks.Count + " trucks now)");
			}
			if (b.RemoteFrom != from)
			{
				b.RemoteFrom = from;
				b.Play.Clear();
				b.PlayTrailer.Clear();
			}
			(s.Trailer ? b.PlayTrailer : b.Play).Add(s, RealClock);
		}

		/// <summary>
		/// In a room, each frame after the step (as <see cref="StandIns"/> does for cars): each truck stand-in kept while the machine it stands
		/// in for has the truck's bodies, else made this machine's physics truck (handed here), passed to the machine that has it now, left
		/// burning (a wreck) or dropped for the drawn rig; one whose states stopped dropped too. Burnt-out wrecks taken away past sight.
		/// </summary>
		private void TruckStandIns(double real, double cx, double cz, bool show)
		{
			for (int i = remoteTruckWrecks.Count - 1; i >= 0; i--)
			{
				TruckBody w = remoteTruckWrecks[i];
				if (w == null || w.Tractor == null)
				{
					remoteTruckWrecks.RemoveAt(i);
					continue;
				}
				Origin.World(w.Tractor.position, out double x, out double z);
				if (!show || (x - cx) * (x - cx) + (z - cz) * (z - cz) > (double)LooseGone * LooseGone)
				{
					DestroyTruck(w);
					remoteTruckWrecks.RemoveAt(i);
				}
			}
			remoteTrucksDone.Clear();
			foreach (KeyValuePair<int, TruckBody> kv in remoteTrucks)
			{
				int c = kv.Key;
				TruckBody b = kv.Value;
				if (b == null || b.Tractor == null || b.Trailer == null)
				{
					remoteTrucksDone.Add(c);
					DestroyTruck(b);
					continue;
				}
				Origin.World(b.Tractor.position, out double x, out double z);
				double dx = x - cx, dz = z - cz;
				bool far = !show || dx * dx + dz * dz > (double)LooseGone * LooseGone;
				if (live.HasBodyOf(c, b.RemoteFrom))
				{
					bool stale = b.Play.Count > 0 && real - b.Play.LastCame > StandInStale && live.LooseBy(c) == 0UL;
					if (far || stale || (b.Play.Count == 0 && b.Age > StandInStale))
					{
						remoteTrucksDone.Add(c);
						DropTruckStandIn(c, b);
					}
					continue;
				}
				Micro.Agent a = live.Mi.Agents[c];
				if (!far && a != null && live.DriverOf(c) == live.Local && b.Alive && !b.Parted && MostPhysics > 0)
				{
					// Handed here: the stand-in drives from here, from where it is and at its newest speed.
					remoteTrucksDone.Add(c);
					ulong was = b.RemoteFrom;
					b.FromRemote();
					b.Ways = live.Mi.WayAhead(c, 6.0, b.WayX, b.WayZ, out bool _);
					b.Want = (float)a.A;
					truckBodies[c] = b;
					madeTrucks++;
					handedIn++;
					Mod.Info("Traffic: truck " + c + " handed here by " + EventLink.Name(was) + " (" + truckBodies.Count + " physics trucks here)");
					continue;
				}
				ulong now2 = OtherWithBody(c);
				if (!far && now2 != 0UL)
				{
					// Handed from one machine to another: played back from the new one's states once they come.
					b.RemoteFrom = now2;
					b.Play.Clear();
					b.PlayTrailer.Clear();
					continue;
				}
				remoteTrucksDone.Add(c);
				DropTruckStandIn(c, b);
			}
			foreach (int c in remoteTrucksDone)
			{
				remoteTrucks.Remove(c);
			}
		}

		/// <summary>A truck stand-in no longer needed: a wreck left where it is (burning out) until the player is past sight, the rest gone for the drawn rig, drawn from where its bodies were.</summary>
		private void DropTruckStandIn(int c, TruckBody b)
		{
			if (b == null)
			{
				return;
			}
			if (!b.Alive || b.Parted)
			{
				remoteTruckWrecks.Add(b);
				burntOut.Add(c);
				return;
			}
			TruckBack(c, b);
		}

		/// <summary>
		/// Truck <paramref name="c"/>, driven by this machine in the simulation with no bodies here (handed here with no stand-in, or after a
		/// state was loaded): bodies made where its rig is drawn (as <see cref="TakeTrucks"/> makes them, without the take: it is this machine's
		/// already), or, with no rig drawn or no room for another, let go to the micro where it is.
		/// </summary>
		private void AdoptTruck(double now, int c, Micro.Agent a)
		{
			if (MostPhysics > 0 && truckBodies.Count < MostTrucks && rigs.TryGetValue(c, out Rig rig) && rig.Go.activeSelf && rig.K.Set)
			{
				TruckBody b = MakeTruckBody();
				if (b != null)
				{
					b.Place(rig.Tractor.position, rig.Tractor.rotation, rig.Trailer.position, rig.Trailer.rotation, (float)a.V);
					b.Car = c;
					Paint(b, c);
					b.Ways = live.Mi.WayAhead(c, 6.0, b.WayX, b.WayZ, out bool _);
					b.Want = (float)a.A;
					rig.Go.SetActive(false);
					truckBodies[c] = b;
					madeTrucks++;
					handedIn++;
					Mod.Info("Traffic: truck " + c + " driven here with no bodies: made where it is drawn");
					return;
				}
			}
			live.Mi.Pose(c, out double x, out double z, out _, out _);
			live.GiveBody(c, x, z);
			Mod.Info("Traffic: truck " + c + " driven here with no bodies to spare: let go to the micro");
		}

		/// <summary>A truck's or a physics car's tyre shot out here: told to the room, every machine bursting it on its own body or stand-in of that car.</summary>
		internal void TyreShot(int car, int wheel)
		{
			if (room != null && car >= 0 && EventLink.InRoom)
			{
				room.Tyre(car, wheel);
			}
		}

		/// <summary>A truck's or a car's tyre shot out on another machine: burst on this machine's body or stand-in of it, if any.</summary>
		private void TyreCame(int car, int wheel)
		{
			if (live == null || car >= live.Count)
			{
				return;
			}
			if (!live.Truck(car))
			{
				TrafficBody body = OwnBody(car);
				if (body == null)
				{
					remote.TryGetValue(car, out body);
				}
				if (body != null)
				{
					TrafficTyrePatch.BurstFromRoom(body, wheel);
				}
				return;
			}
			TruckBody b = OwnTruck(car);
			if (b == null)
			{
				remoteTrucks.TryGetValue(car, out b);
			}
			b?.Burst(wheel);
		}

		/// <summary>Every truck stand-in and remote wreck gone (the traffic let go, a state loaded, the race over).</summary>
		private void ClearTruckStandIns()
		{
			foreach (TruckBody b in remoteTrucks.Values)
			{
				DestroyTruck(b);
			}
			remoteTrucks.Clear();
			foreach (TruckBody b in remoteTruckWrecks)
			{
				DestroyTruck(b);
			}
			remoteTruckWrecks.Clear();
		}

		/// <summary>
		/// A physics truck's objects: the tractor and the trailer each its own rigidbody with its box, mesh and wheels (scene objects of their
		/// own, so the floating origin moves them), the joint and the wheels' contacts (<see cref="TruckBody.Setup"/>), the enemy car's smoke
		/// and fire copied on, a headlight.
		/// </summary>
		private TruckBody MakeTruckBody()
		{
			try
			{
				if (truckMaterial == null)
				{
					if (truckShader == null)
					{
						return null;
					}
					truckMaterial = TruckMesh.Material(truckShader);
					truckAssets?.Add(truckMaterial);
				}
				float s = TruckMesh.Scale;
				GameObject tgo = new GameObject("Traffic truck (physics)") { layer = layer };
				tgo.transform.SetParent(transform, false);
				GameObject rgo = new GameObject("Traffic trailer (physics)") { layer = layer };
				rgo.transform.SetParent(transform, false);
				Part(tgo.transform, "Tractor", TruckMesh.Tractor);
				Part(rgo.transform, "Trailer", TruckMesh.Trailer);
				BoxCollider tb = tgo.AddComponent<BoxCollider>();
				tb.center = new Vector3(0f, 2.15f, (TruckModel.TractorEnds[0] + TruckModel.TractorEnds[1]) / 2f) * s;
				tb.size = new Vector3(2f * TruckModel.HalfWidth, 3.1f, TruckModel.TractorEnds[1] - TruckModel.TractorEnds[0]) * s;
				BoxCollider rb = rgo.AddComponent<BoxCollider>();
				rb.center = new Vector3(0f, 2.55f, (TruckModel.TrailerEnds[0] + TruckModel.TrailerEnds[1]) / 2f) * s;
				rb.size = new Vector3(2f * TruckModel.HalfWidth, 3.1f, TruckModel.TrailerEnds[1] - TruckModel.TrailerEnds[0]) * s;
				TruckBody b = tgo.AddComponent<TruckBody>();
				b.Owner = this;
				b.GroundMask = groundMask;
				b.Tractor = tgo.AddComponent<Rigidbody>();
				b.Trailer = rgo.AddComponent<Rigidbody>();
				TruckPart cab = tgo.AddComponent<TruckPart>();
				cab.Truck = b;
				cab.Tractor = true;
				// The enemy car's component on the cab (after its TruckPart: its setup is skipped for a truck, TruckDamage), off, so the game's
				// weapons find the cab and their hits come to the truck.
				b.Enemy = tgo.AddComponent<EnemyController>();
				b.Enemy.enabled = false;
				b.Enemy.alive = true;
				rgo.AddComponent<TruckPart>().Truck = b;
				int n = TruckModel.TractorWheels.Length / 3, m = TruckModel.TrailerWheels.Length / 3;
				b.TractorWheels = new Transform[n];
				b.TrailerWheels = new Transform[m];
				b.Steers = new bool[n];
				for (int i = 0; i < n; i++)
				{
					b.TractorWheels[i] = Part(tgo.transform, "Wheel" + i, TruckMesh.Wheel);
					b.TractorWheels[i].localPosition = TruckMesh.WheelAt(TruckModel.TractorWheels, i, out b.Steers[i]);
				}
				for (int i = 0; i < m; i++)
				{
					b.TrailerWheels[i] = Part(rgo.transform, "Wheel" + i, TruckMesh.Wheel);
					b.TrailerWheels[i].localPosition = TruckMesh.WheelAt(TruckModel.TrailerWheels, i, out bool _);
				}
				float carMass = tm != null && tm.playerCarController != null && tm.playerCarController.rb != null ? tm.playerCarController.rb.mass : CarKg;
				b.Setup(carMass / CarKg);
				CarControllerNew enemyCar = tm != null && tm.enemyCarPrefab != null ? tm.enemyCarPrefab.GetComponentInChildren<CarControllerNew>(true) : null;
				b.SetHealth(enemyCar != null && enemyCar.carStats != null ? enemyCar.carStats.health : 100f);
				Effects(b);
				b.Headlight = TruckLamp(tgo.transform);
				try
				{
					tgo.tag = "Enemy";
					rgo.tag = "Enemy";
				}
				catch (Exception)
				{
					// No such tag in this build: the crash sounds only.
				}
				return b;
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("A physics truck could not be made: " + e.Message);
				return null;
			}
		}

		/// <summary>The enemy car's smoke and fire copied onto the tractor's cab (off until hurt or wrecked), its explosions and sounds.</summary>
		private void Effects(TruckBody b)
		{
			EnemyController ec = tm != null && tm.enemyCarPrefab != null ? tm.enemyCarPrefab.GetComponentInChildren<EnemyController>(true) : null;
			if (ec == null)
			{
				return;
			}
			// Over the engine: on the hood top (1.86 m up) ahead of the cab.
			Vector3 at = new Vector3(0f, 1.95f, 4.6f) * TruckMesh.Scale;
			EnemyCarEffectController fx = ec.effectsController;
			if (fx != null)
			{
				b.Smoke = Copy(fx.smokeEffect, b.Tractor.transform, at);
				if (b.Smoke != null)
				{
					b.SmokeRate = b.Smoke.emission.rateOverTimeMultiplier;
				}
				b.Fire = Copy(fx.fireEffect, b.Tractor.transform, at);
				b.SmallBang = fx.smallExplosionEffect;
				b.TyreFx = fx;
				b.BigBang = fx.bigExplosionEffect;
			}
			b.DestroySound = ec.destroySound;
			b.ExplodedSounds = ec.explodedSounds;
		}

		private static ParticleSystem Copy(ParticleSystem from, Transform parent, Vector3 at)
		{
			if (from == null)
			{
				return null;
			}
			GameObject go = Instantiate(from.gameObject, parent, false);
			go.transform.localPosition = at;
			go.transform.localScale = Vector3.one * 2f;
			ParticleSystem ps = go.GetComponent<ParticleSystem>();
			if (ps != null)
			{
				ParticleSystem.EmissionModule e = ps.emission;
				e.enabled = false;
				ps.Play(true);
			}
			return ps;
		}
	}
}
