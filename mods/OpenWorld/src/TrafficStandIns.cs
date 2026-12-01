using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// Part of <see cref="TrafficCars"/>: the physics cars in a room (the rework's phase 6, <c>docs/TRAFFIC_REWORK.md</c> §4 Rooms; the old
	/// room's rules from <c>traffic-test-branch</c>). Who drives each body is settled in the simulation (<see cref="TrafficLive.DriverOf"/>);
	/// this is what each machine does about it:
	///
	/// <para>- Only the machine whose player is nearest a car takes it (<see cref="TrafficLive.NearestHere"/>: only its ground is loaded round
	///   it), and the driver hands a car on to a player clearly nearer (<see cref="TrafficLive.HandTo"/>, <see cref="TrafficLive.HandBody"/>):
	///   its body becomes a stand-in here in place, and the stand-in there becomes the physics car (or, with none there yet, a body is made
	///   where the car is drawn; with no body to spare there, it is let go to the micro).</para>
	/// <para>- Each machine sends its bodies' states about 15 times a second, unreliably (<see cref="TrafficRoom.State"/>: the cars it drives,
	///   holds still or has lying loose), and draws the cars another machine has the body of as stand-ins played back a little behind those
	///   states (<see cref="TrafficRoom.Playback"/>), so a car knocked off its line, on its side or burning looks so everywhere; with no states
	///   (too many stand-ins, or they stopped coming) the car is drawn from the simulation as any car, on its line.</para>
	/// <para>- A hit on a stand-in goes to the machine with the body (<see cref="TrafficRoom.Damage"/>), whose smoke or wreck comes back in its
	///   states.</para>
	/// The tractor trailers the same way (<see cref="TrafficTrucks"/>' room part): two states each, the tractor's and the trailer's.
	/// Alone none of this runs: there is no room, every car is nearest here and nothing is handed on.
	/// </summary>
	internal sealed partial class TrafficCars
	{
		/// <summary>How often this machine sends its bodies' states (seconds): 15 a second.</summary>
		private const double StatesEvery = 1.0 / 15.0;

		/// <summary>The most stand-ins drawn at once (each is a pooled body; past it, cars are drawn from the simulation).</summary>
		private const int MostStandIns = 16;

		/// <summary>A stand-in is made for a car within this of the player (units, past the physics cars' reach); dropped past <see cref="LooseGone"/>.</summary>
		internal const double StandInNear = TrafficRoom.StandInNear;

		/// <summary>A stand-in of a car in its day with no state for this long (seconds) goes back to being drawn from the simulation.</summary>
		private const double StandInStale = 2.0;

		/// <summary>Stand-ins of the cars whose bodies other machines have, and wrecks left burning until they explode.</summary>
		private readonly Dictionary<int, TrafficBody> remote = new Dictionary<int, TrafficBody>();
		private readonly List<TrafficBody> remoteWrecks = new List<TrafficBody>();
		private readonly List<int> remoteDone = new List<int>();
		/// <summary>Cars whose stand-in burnt out here: not made again from the last states of the wreck still burning there.</summary>
		private readonly HashSet<int> burntOut = new HashSet<int>();
		private readonly List<TrafficRoom.State> outStates = new List<TrafficRoom.State>();
		private double nextStates;
		/// <summary>A clock that runs on fixed steps (kept to real time), for the stand-ins' playback in their physics steps.</summary>
		private double fixedClock = double.NaN;
		/// <summary>For the overlay: cars handed here and away, stand-ins made, hits on stand-ins sent, hits from stand-ins elsewhere taken.</summary>
		private int handedIn, handedOut, standInsMade, hitsOut, hitsIn;

		/// <summary>This machine's real clock (the states' stamps and the playback: each machine's own, never compared with another's).</summary>
		private static double RealClock => Time.realtimeSinceStartupAsDouble;

		/// <summary>The stand-ins' clock: real time, in fixed steps.</summary>
		internal double FixedClock => double.IsNaN(fixedClock) ? RealClock : fixedClock;

		private void FixedUpdate()
		{
			double real = RealClock;
			fixedClock = double.IsNaN(fixedClock) || Math.Abs(fixedClock + Time.fixedDeltaTime - real) > 0.25 ? real : fixedClock + Time.fixedDeltaTime;
		}

		/// <summary>The room's call-backs for the bodies: their states coming, hits on a stand-in elsewhere.</summary>
		private void WireBodies(TrafficRoom r)
		{
			r.BodyCame = BodyCame;
			r.TyreCame = TyreCame;
			r.Damaged = (car, amount) =>
			{
				TrafficBody b = OwnBody(car);
				if (b != null)
				{
					hitsIn++;
					b.Damage(amount);
					return;
				}
				TruckBody t = OwnTruck(car);
				if (t != null)
				{
					hitsIn++;
					t.Damage(amount);
				}
			};
		}

		/// <summary>This machine's own body of car <paramref name="car"/> (driven, on its way, standing or loose), or null.</summary>
		private TrafficBody OwnBody(int car)
		{
			if (bodies.TryGetValue(car, out TrafficBody b) && b != null)
			{
				return b;
			}
			if (waying.TryGetValue(car, out b) && b != null)
			{
				return b;
			}
			if (standing.TryGetValue(car, out b) && b != null)
			{
				return b;
			}
			foreach (TrafficBody l in loose)
			{
				if (l != null && l.Car == car)
				{
					return l;
				}
			}
			return null;
		}

		/// <summary>A hit on a stand-in here: sent to machine <paramref name="from"/>, which has car <paramref name="car"/>'s body.</summary>
		internal void RemoteHit(int car, ulong from, float amount)
		{
			if (room != null && amount > 0f)
			{
				hitsOut++;
				room.Damage(from, car, amount);
			}
		}

		/// <summary>
		/// In a room, each frame after the step: this machine's bodies' states sent (every <see cref="StatesEvery"/>): the cars it drives, holds
		/// still or has lying loose (not those driving their way out of a spot or into one: every machine draws those alike from the simulation),
		/// those within <see cref="TrafficRoom.StatesNear"/> of another player.
		/// </summary>
		private void SendBodies()
		{
			if (room == null || !EventLink.InRoom)
			{
				return;
			}
			double now = RealClock;
			if (now < nextStates && now >= nextStates - 1.0)
			{
				return;
			}
			nextStates = now + StatesEvery;
			outStates.Clear();
			foreach (KeyValuePair<int, TrafficBody> kv in bodies)
			{
				AddState(kv.Key, kv.Value, false, false);
			}
			foreach (KeyValuePair<int, TrafficBody> kv in standing)
			{
				AddState(kv.Key, kv.Value, true, kv.Value != null && kv.Value.FromStand && live.Where(kv.Key, out _, out _) == TrafficLive.Parked);
			}
			foreach (TrafficBody b in loose)
			{
				if (b != null && b.Car >= 0)
				{
					AddState(b.Car, b, true, false);
				}
			}
			TruckStates();
			room.SendStates(now, outStates);
		}

		private void AddState(int car, TrafficBody b, bool loose, bool dark)
		{
			if (b == null || b.Remote || !b.gameObject.activeSelf)
			{
				return;
			}
			Vector3 p = b.Rb.position;
			Origin.World(p, out double x, out double z);
			if (!live.OtherPlayerWithin(x, z, TrafficRoom.StatesNear))
			{
				return;
			}
			Quaternion q = b.Rb.rotation;
			Vector3 v = b.Rb.isKinematic ? Vector3.zero : b.Rb.linearVelocity;
			outStates.Add(new TrafficRoom.State
			{
				Car = car,
				X = (float)x,
				Y = p.y,
				Z = (float)z,
				Qx = q.x,
				Qy = q.y,
				Qz = q.z,
				Qw = q.w,
				Vx = v.x,
				Vy = v.y,
				Vz = v.z,
				Health = Mathf.Clamp(b.Health, 0f, 100f),
				Flags = (byte)((b.Alive ? TrafficRoom.FlagAlive : 0) | (b.Smoking ? TrafficRoom.FlagHurt : 0) | (loose || b.Loose || b.Brake ? TrafficRoom.FlagLoose : 0) | (dark ? TrafficRoom.FlagDark : 0)),
			});
		}

		/// <summary>
		/// A body's state from machine <paramref name="from"/>: into its car's stand-in (one made, within <see cref="StandInNear"/> and while
		/// there are fewer than <see cref="MostStandIns"/>), if that machine has the car's body as this machine's simulation has it.
		/// </summary>
		private void BodyCame(ulong from, TrafficRoom.State s)
		{
			if (live != null && s.Car >= 0 && s.Car < live.Count && live.Truck(s.Car))
			{
				TruckCame(from, s);
				return;
			}
			if (live == null || s.Car < 0 || s.Car >= live.Count || !live.HasBodyOf(s.Car, from) || OwnBody(s.Car) != null)
			{
				return;
			}
			double now = RealClock;
			if (!remote.TryGetValue(s.Car, out TrafficBody b) || b == null)
			{
				remote.Remove(s.Car);
				if (!s.Alive && burntOut.Contains(s.Car))
				{
					return;
				}
				double dx = s.X - live.PlayerX, dz = s.Z - live.PlayerZ;
				if (!Mod.ShowTraffic.Value || remote.Count >= MostStandIns || bodySpare.Count == 0 || physicsFailed || dx * dx + dz * dz > StandInNear * StandInNear)
				{
					return;
				}
				b = bodySpare.Pop();
				Wears(s.Car, out int look, out int paint);
				if (b.Skin != null)
				{
					b.Skin.ApplySkin(SkinFor(look, paint));
				}
				b.LookIndex = look;
				b.BeginRemote(this, s.Car, from);
				b.Place(Origin.Local(s.X, s.Y, s.Z), new Quaternion(s.Qx, s.Qy, s.Qz, s.Qw));
				remote[s.Car] = b;
				standInsMade++;
				HideDrawn(s.Car);
				Mod.Info("Traffic: car " + s.Car + "'s body is " + EventLink.Name(from) + "'s: a stand-in here (" + remote.Count + " now)");
			}
			if (b.RemoteFrom != from)
			{
				b.RemoteFrom = from;
				b.Play.Clear();
			}
			b.Play.Add(s, now);
		}

		/// <summary>Car <paramref name="c"/>'s drawn copy hidden (its stand-in or body is drawn).</summary>
		private void HideDrawn(int c)
		{
			if (drawn.TryGetValue(c, out View v))
			{
				if (v.Go.activeSelf)
				{
					v.Go.SetActive(false);
				}
				if (v.Light != null)
				{
					v.Light.enabled = false;
				}
			}
		}

		/// <summary>
		/// In a room, each frame after the step: each stand-in kept while the machine it stands in for has the car's body, else made this
		/// machine's physics car (the car handed here), passed to the machine that has it now, left burning (a wreck) or dropped for the drawn
		/// copy; one whose states stopped dropped too (a car out of its day kept where it was last, as nothing else draws it). Then any car the
		/// simulation says this machine drives with no body here (handed here with no stand-in, or after a state was loaded) given a body
		/// where it is drawn, or let go to the micro.
		/// </summary>
		private void StandIns(double now, double cx, double cz, bool show)
		{
			if (room == null)
			{
				return;
			}
			for (int i = remoteWrecks.Count - 1; i >= 0; i--)
			{
				if (remoteWrecks[i] == null)
				{
					remoteWrecks.RemoveAt(i);
				}
			}
			remoteDone.Clear();
			double real = RealClock;
			foreach (KeyValuePair<int, TrafficBody> kv in remote)
			{
				int c = kv.Key;
				TrafficBody b = kv.Value;
				if (b == null)
				{
					// Destroyed under us: only a wreck's explosion does that.
					remoteDone.Add(c);
					burntOut.Add(c);
					continue;
				}
				Origin.World(b.Rb.position, out double x, out double z);
				double dx = x - cx, dz = z - cz;
				bool far = !show || dx * dx + dz * dz > (double)LooseGone * LooseGone;
				if (live.HasBodyOf(c, b.RemoteFrom))
				{
					bool stale = b.Play.Count > 0 && real - b.Play.LastCame > StandInStale && live.LooseBy(c) == 0UL;
					if (far || stale || (b.Play.Count == 0 && b.Age > StandInStale))
					{
						remoteDone.Add(c);
						DropStandIn(c, b, x, z);
					}
					continue;
				}
				Micro.Agent a = live.Mi.Agents[c];
				if (!far && a != null && live.DriverOf(c) == live.Local && b.Alive && MostPhysics > 0)
				{
					// Handed here: the stand-in drives from here, from where it is and at its newest speed.
					remoteDone.Add(c);
					ulong was = b.RemoteFrom;
					b.FromRemote();
					b.Ways = live.Mi.WayAhead(c, 4.0, b.WayX, b.WayZ, out bool _);
					b.Want = (float)a.A;
					bodies[c] = b;
					madePhysical++;
					handedIn++;
					Mod.Info("Traffic: car " + c + " handed here by " + EventLink.Name(was) + " (" + PhysicsCount + " physics cars here)");
					continue;
				}
				ulong now2 = OtherWithBody(c);
				if (!far && now2 != 0UL)
				{
					// Handed from one machine to another: played back from the new one's states once they come, coasting meanwhile.
					b.RemoteFrom = now2;
					b.Play.Clear();
					continue;
				}
				remoteDone.Add(c);
				DropStandIn(c, b, x, z);
			}
			foreach (int c in remoteDone)
			{
				remote.Remove(c);
			}
			TruckStandIns(real, cx, cz, show);
			if (!show)
			{
				return;
			}
			// A car this machine drives in the simulation with no body here.
			foreach (int c in live.Mi.Active)
			{
				Micro.Agent a = live.Mi.Agents[c];
				if (a == null || !a.Driven || live.DriverOf(c) != live.Local || bodies.ContainsKey(c) || waying.ContainsKey(c) || standing.ContainsKey(c)
					|| live.Taking(c) || live.Giving(c) || live.Losing(c) || remote.ContainsKey(c))
				{
					continue;
				}
				if (live.Truck(c))
				{
					if (!truckBodies.ContainsKey(c) && !remoteTrucks.ContainsKey(c))
					{
						AdoptTruck(now, c, a);
					}
					continue;
				}
				Adopt(now, c, a);
			}
		}

		/// <summary>The machine other than this one (and the stand-in's) that has car <paramref name="c"/>'s body now, or 0.</summary>
		private ulong OtherWithBody(int c)
		{
			ulong d = live.DriverOf(c);
			if (d != 0UL && d != live.Local)
			{
				return d;
			}
			d = live.HolderOf(c);
			if (d != 0UL && d != live.Local)
			{
				return d;
			}
			d = live.LooseBy(c);
			return d != live.Local ? d : 0UL;
		}

		/// <summary>
		/// Car <paramref name="c"/>, driven by this machine in the simulation with no body here: a body made where it is drawn (as
		/// <c>TakeNearest</c> makes one, without the take: it is this machine's already), or, with none to spare or no drawn copy, let go to the
		/// micro where it is.
		/// </summary>
		private void Adopt(double now, int c, Micro.Agent a)
		{
			if (MostPhysics > 0 && bodySpare.Count > 0 && drawn.TryGetValue(c, out View v) && !double.IsNaN(v.LastX) && v.Root != null)
			{
				TrafficBody b = bodySpare.Pop();
				Wears(c, out int look, out int paint);
				if (b.Skin != null)
				{
					b.Skin.ApplySkin(SkinFor(look, paint));
				}
				b.LookIndex = look;
				Vector3 fwd = v.Root.forward;
				PlaceAsDrawn(b, v, 0.15f);
				b.Begin(this, c, fwd * (float)a.V);
				LearnStats(b);
				b.Ways = live.Mi.WayAhead(c, 4.0, b.WayX, b.WayZ, out bool _);
				b.Want = (float)a.A;
				HideDrawn(c);
				bodies[c] = b;
				madePhysical++;
				handedIn++;
				Mod.Info("Traffic: car " + c + " driven here with no body: one made where it is drawn");
				return;
			}
			live.Mi.Pose(c, out double x, out double z, out _, out _);
			live.GiveBody(c, x, z);
			Mod.Info("Traffic: car " + c + " driven here with no body to spare: let go to the micro");
		}

		/// <summary>
		/// A stand-in no longer needed: a burning one left to explode where it is, a smoking one destroyed (its smoke can't be stopped), the rest
		/// back to the pool, the drawn copy (if any) drawn from where it was.
		/// </summary>
		private void DropStandIn(int c, TrafficBody b, double x, double z)
		{
			if (b == null)
			{
				return;
			}
			HandBack(c, b, x, z);
			if (!b.Alive)
			{
				remoteWrecks.Add(b);
				burntOut.Add(c);
			}
			else if (b.Smoking)
			{
				Destroy(b.gameObject);
			}
			else
			{
				Release(b);
			}
		}

		/// <summary>Every stand-in gone (the traffic let go, a state loaded, the race over).</summary>
		private void ClearStandIns()
		{
			foreach (TrafficBody b in remote.Values)
			{
				if (b != null)
				{
					Destroy(b.gameObject);
				}
			}
			remote.Clear();
			foreach (TrafficBody b in remoteWrecks)
			{
				if (b != null)
				{
					Destroy(b.gameObject);
				}
			}
			remoteWrecks.Clear();
			ClearTruckStandIns();
			burntOut.Clear();
		}

		/// <summary>The overlay's room part.</summary>
		private string RoomStatus()
		{
			if (room == null || !EventLink.InRoom)
			{
				return "";
			}
			return "; room: " + (room.IsHost ? "host" : "behind " + drawBehind.ToString("0.00") + " s, " + room.BundlesWaiting + " bundles waiting") + ", stand-ins " + remote.Count
				+ " and " + remoteTrucks.Count + " trucks (made " + standInsMade + ", states in " + room.BodiesIn + "), handed in " + handedIn + " and out " + handedOut + ", hits sent " + hitsOut + " and taken " + hitsIn;
		}
	}

	/// <summary>
	/// A physics car's tyre shot out (the game's <see cref="CarTireDamage"/> bursting it: its wheel gone, its grip and spring off for its
	/// <c>deadTime</c>, 45 s for the traffic's): in a room told to everybody, as a truck's is (<see cref="TrafficRoom.Tyre"/>), so the machine
	/// driving it feels it and every machine drawing it shows it, not only the one that shot it.
	/// </summary>
	[HarmonyLib.HarmonyPatch(typeof(CarTireDamage), "Burst")]
	internal static class TrafficTyrePatch
	{
		/// <summary>Set while a burst from the room is applied, so it isn't told to the room again.</summary>
		private static bool fromRoom;
		private static System.Reflection.MethodInfo burst, bind;

		private static void Postfix(CarTireDamage __instance, int index)
		{
			try
			{
				if (!fromRoom && __instance != null && __instance.TryGetComponent(out TrafficBody b) && b.Car >= 0)
				{
					b.Owner?.TyreShot(b.Car, index);
				}
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("A car's tyre could not be told to the room: " + e.Message);
			}
		}

		/// <summary>Car <paramref name="body"/>'s tyre <paramref name="wheel"/> burst as another machine says (unless it is burst already).</summary>
		internal static void BurstFromRoom(TrafficBody body, int wheel)
		{
			try
			{
				if (body == null || body.Cc == null || body.Cc.wheels == null || wheel < 0 || wheel >= body.Cc.wheels.Length
					|| body.Cc.wheels[wheel] == null || body.Cc.wheels[wheel].deadTime > 0f || !body.TryGetComponent(out CarTireDamage tyres))
				{
					return;
				}
				bind ??= HarmonyLib.AccessTools.Method(typeof(CarTireDamage), "Bind");
				burst ??= HarmonyLib.AccessTools.Method(typeof(CarTireDamage), "Burst");
				if (bind == null || burst == null || !(bind.Invoke(tyres, null) is bool bound) || !bound)
				{
					return;
				}
				fromRoom = true;
				burst.Invoke(tyres, new object[] { wheel });
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("A car's tyre from the room could not be burst: " + e.Message);
			}
			finally
			{
				fromRoom = false;
			}
		}
	}
}
