using System;
using System.Collections.Generic;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// The highway's guard rail in the game (<see cref="GuardRails"/> says where): galvanized W-beam on steel posts, a panel and its
	/// posts one piece with its own box collider, made when first near the car and shown while near and on loaded ground. A hard hit
	/// breaks a piece loose (<see cref="GuardRailPiece"/>): the owner, 2026-12-01, "try not to make them too fragile": a scrape or a
	/// glancing blow at highway speed only dents it, as a real rail redirects a car; a hit square on at about 65 km/h, a steep one at
	/// highway speed, or a few hard knocks in the same place tear the panel off, the car carrying on through with some of its speed.
	/// Broken pieces stay broken for the race. Laid out on the main thread once the traffic lights are (it keeps clear of their poles).
	/// In a room every panel broken on any machine is broken on every machine (<see cref="RailRoom"/>); the dents short of a break and
	/// the debris' flights are each machine's own.
	/// </summary>
	internal sealed class GuardRailView : MonoBehaviour
	{
		/// <summary>How far a piece is drawn and solid (units: about 210 m).</summary>
		private const float Reach = 700f;
		/// <summary>How long a broken piece lies about before it goes (s), and how far from the car it may be.</summary>
		private const float DebrisLife = 60f, DebrisReach = 1500f;

		private TrackManager tm;
		private Shader shader;
		private Material steel;
		private System.Threading.Tasks.Task layout;
		private bool built, failed;
		private GameObject[] made;
		private bool[] broken;
		private readonly List<(GameObject go, float at)> debris = new List<(GameObject, float)>();
		private readonly List<Mesh> meshes = new List<Mesh>();
		private int next;
		private RailRoom room;
		private bool helloSent;
		internal float CarMass = 1200f;

		internal void Setup(TrackManager track, Shader lit, WorldAssets assets)
		{
			tm = track;
			shader = lit;
			room = new RailRoom(Weather.Seed, new Link());
			try
			{
				layout = System.Threading.Tasks.Task.Run(() => Junctions.Ensure());
				steel = new Material(shader) { name = "OpenWorld Guard Rail", hideFlags = HideFlags.HideAndDontSave };
				Color galvanized = new Color(0.66f, 0.68f, 0.70f);
				if (steel.HasProperty("_BaseColor"))
				{
					steel.SetColor("_BaseColor", galvanized);
				}
				if (steel.HasProperty("_Color"))
				{
					steel.SetColor("_Color", galvanized);
				}
				if (steel.HasProperty("_Metallic"))
				{
					steel.SetFloat("_Metallic", 0.55f);
				}
				if (steel.HasProperty("_Smoothness"))
				{
					steel.SetFloat("_Smoothness", 0.45f);
				}
				assets.Add(steel);
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("The guard rail's material could not be made (no guard rail): " + e);
				failed = true;
			}
		}

		private void Update()
		{
			// The room's messages are read even before the rail is laid out (or if it failed): the host must hear every break to answer a Hello.
			ReadMessages();
			if (failed || tm == null || layout == null || !layout.IsCompleted || !SignalHeads.LaidOut)
			{
				return;
			}
			try
			{
				if (!built)
				{
					built = true;
					if (layout.IsFaulted)
					{
						throw layout.Exception;
					}
					float started = Time.realtimeSinceStartup;
					GuardRails.Build();
					made = new GameObject[GuardRails.Pieces.Count];
					broken = new bool[GuardRails.Pieces.Count];
					Mod.Log.LogInfo("Guard rail: " + GuardRails.Runs.Count + " runs on the highway, " + (GuardRails.Length() / 3300.0).ToString("0.0") + " km, " + GuardRails.Pieces.Count + " panels, laid out in "
						+ ((Time.realtimeSinceStartup - started) * 1000f).ToString("0") + " ms");
					if (!helloSent)
					{
						helloSent = true;
						room.Hello();
					}
				}
				ApplyRoom();
				Frame();
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("The guard rail stopped: " + e);
				failed = true;
			}
		}

		/// <summary>A slice of the pieces looked at each frame (all of them every 8 frames): shown near the car, hidden past it; old debris cleared.</summary>
		private void Frame()
		{
			CarControllerNew car = tm.playerCarController;
			if (car == null || made.Length == 0)
			{
				return;
			}
			if (car.rb != null)
			{
				CarMass = Mathf.Max(100f, car.rb.mass);
			}
			Origin.World(car.transform.position, out double cx, out double cz);
			Streamer streamer = Streamer.Instance;
			int slice = Math.Max(1, (made.Length + 7) / 8);
			for (int k = 0; k < slice; k++, next++)
			{
				if (next >= made.Length)
				{
					next = 0;
				}
				if (broken[next])
				{
					continue;
				}
				GuardRails.Piece p = GuardRails.Pieces[next];
				double dx = p.Ax - cx, dz = p.Az - cz;
				bool show = dx * dx + dz * dz < Reach * Reach && (streamer == null || streamer.IsLoadedAt(p.Ax, p.Az));
				if (show && made[next] == null)
				{
					made[next] = Make(next);
				}
				if (made[next] != null && made[next].activeSelf != show)
				{
					made[next].SetActive(show);
				}
			}
			for (int k = debris.Count - 1; k >= 0; k--)
			{
				(GameObject go, float at) = debris[k];
				if (go == null || Time.time - at > DebrisLife || (go.transform.position - car.transform.position).sqrMagnitude > DebrisReach * DebrisReach)
				{
					if (go != null)
					{
						Destroy(go);
					}
					debris.RemoveAt(k);
				}
			}
		}

		/// <summary>Piece <paramref name="index"/>'s object: posts in its own mesh, the beam a child (dented on its own), a box collider, the breaking.</summary>
		private GameObject Make(int index)
		{
			GuardRails.Piece p = GuardRails.Pieces[index];
			double fx = p.Bx - p.Ax, fz = p.Bz - p.Az;
			float len = (float)Math.Sqrt(fx * fx + fz * fz);
			Vector3 fwd = len > 1e-4f ? new Vector3((float)(fx / len), 0f, (float)(fz / len)) : Vector3.forward;
			Quaternion rot = Quaternion.LookRotation(fwd, Vector3.up);
			// Local x is toward the road (the right of along, or its left).
			float toward = Vector3.Dot(rot * Vector3.right, new Vector3((float)p.Nx, 0f, (float)p.Nz)) >= 0f ? 1f : -1f;
			float rise = (float)(p.By - p.Ay);

			GameObject go = new GameObject("Guard Rail " + index);
			go.transform.SetParent(transform, false);
			go.transform.SetPositionAndRotation(Origin.Local(p.Ax, (float)(p.Ay + Network.Lift), p.Az), rot);

			GuardRailMesh.Build(p, len, rise, toward, out GuardRailMesh.Part beamPart, out GuardRailMesh.Part postPart);
			GameObject beamGo = new GameObject("Beam");
			beamGo.transform.SetParent(go.transform, false);
			beamGo.AddComponent<MeshFilter>().sharedMesh = Built(beamPart, "OpenWorld Guard Rail Beam");
			beamGo.AddComponent<MeshRenderer>().sharedMaterial = steel;
			if (postPart.V.Count > 0)
			{
				go.AddComponent<MeshFilter>().sharedMesh = Built(postPart, "OpenWorld Guard Rail Posts");
				go.AddComponent<MeshRenderer>().sharedMaterial = steel;
			}

			// Solid from the face back a car's width of a step (so a fast car doesn't pass through it between physics steps), the
			// beam's height (an end's lower).
			BoxCollider box = go.AddComponent<BoxCollider>();
			float tall = p.EndA || p.EndB ? 1.5f : GuardRailMesh.Profile[0].x;
			box.center = new Vector3(toward * -1.25f, rise * 0.5f + tall * 0.5f, len * 0.5f);
			box.size = new Vector3(2.6f, tall + Mathf.Abs(rise), len);
			GuardRailPiece piece = go.AddComponent<GuardRailPiece>();
			piece.View = this;
			piece.Index = index;
			piece.Beam = beamGo.transform;
			piece.Normal = new Vector3((float)p.Nx, 0f, (float)p.Nz);
			piece.Toward = toward;
			return go;
		}

		/// <summary>A Unity mesh of <paramref name="part"/>, its normals as built (never Unity's RecalculateNormals: see <see cref="GuardRailMesh"/>).</summary>
		private Mesh Built(GuardRailMesh.Part part, string name)
		{
			Mesh m = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
			m.SetVertices(part.V);
			m.SetNormals(part.N);
			m.SetTriangles(part.T, 0);
			m.RecalculateBounds();
			meshes.Add(m);
			return m;
		}

		/// <summary>The room's guard rail messages come since the last frame, read in order.</summary>
		private void ReadMessages()
		{
			List<(ulong from, byte[] data)> list = RailRoom.Take();
			if (list == null || room == null)
			{
				return;
			}
			foreach ((ulong from, byte[] data) in list)
			{
				try
				{
					room.Receive(from, data);
				}
				catch (Exception e)
				{
					Mod.Log.LogWarning("Guard rail: a message could not be read: " + e.Message);
				}
			}
		}

		/// <summary>
		/// The panels other machines broke, broken here: one shown near the car torn loose with the breaker's debris velocity (from
		/// still if it broke before this machine heard), one not shown (or never made) just gone.
		/// </summary>
		private void ApplyRoom()
		{
			List<RailRoom.Break> list = room.TakeFresh();
			if (list == null)
			{
				return;
			}
			foreach (RailRoom.Break b in list)
			{
				if (b.Index < 0 || b.Index >= made.Length || broken[b.Index])
				{
					continue;
				}
				GameObject go = made[b.Index];
				if (go != null && go.activeInHierarchy && go.TryGetComponent(out GuardRailPiece piece))
				{
					piece.Tear(new Vector3(b.Vx, b.Vy, b.Vz), false);
					continue;
				}
				if (go != null)
				{
					Destroy(go);
				}
				broken[b.Index] = true;
				made[b.Index] = null;
			}
		}

		/// <summary>
		/// Piece <paramref name="index"/> broken loose: kept off the list for the race, its object now debris. Broken here
		/// (<paramref name="local"/>), the room is told and the panels either side take some of the blow; broken by another machine,
		/// the panels either side are left to its own breaks.
		/// </summary>
		internal void Broke(int index, GameObject go, Vector3 fling, bool local)
		{
			broken[index] = true;
			made[index] = null;
			debris.Add((go, Time.time));
			if (!local)
			{
				return;
			}
			room.Broke(index, fling.x, fling.y, fling.z);
			// The panels either side lose their splice and take some of the blow.
			for (int d = -1; d <= 1; d += 2)
			{
				int j = index + d;
				if (j >= 0 && j < made.Length && GuardRails.Pieces[j].Run == GuardRails.Pieces[index].Run && made[j] != null && made[j].TryGetComponent(out GuardRailPiece other))
				{
					other.Hurt(GuardRailPiece.Breaks * 0.25f);
				}
			}
		}

		/// <summary>The guard rail's messages go through the game's network (in a room); the host answers a Hello.</summary>
		private sealed class Link : RailRoom.ILink
		{
			public bool InRoom => EventLink.InRoom;

			public bool IsHost => !EventLink.InRoom || HalfGripTools.Net.IsHost;

			public void ToHost(byte[] data)
			{
				EventLink.RailToHost(data);
			}

			public void ToAll(byte[] data)
			{
				EventLink.RailToAll(data);
			}

			public void ToOne(ulong to, byte[] data)
			{
				EventLink.RailToOne(to, data);
			}
		}

		private void OnDestroy()
		{
			foreach (Mesh m in meshes)
			{
				if (m != null)
				{
					Destroy(m);
				}
			}
			meshes.Clear();
		}
	}

	/// <summary>
	/// One guard rail panel's breaking. A hit counts by how fast the car was going into the rail (square to it): under
	/// <see cref="Free"/> (about 6 m/s) nothing; over it the excess squared, times the car's mass over the player car's, builds up as
	/// damage (the beam dented back as it does) and at <see cref="Breaks"/> the panel tears loose. A real W-beam contains a car at 100 km/h
	/// and 25 degrees (about 12 m/s into it): here that dents it, and four or five such hits in one place break it; 18 m/s square on
	/// (65 km/h straight in, or a 30 degree hit at 130 km/h) breaks it at once.
	/// </summary>
	internal sealed class GuardRailPiece : MonoBehaviour
	{
		/// <summary>Speed into the rail (units a second) that does nothing, and the damage that breaks it ((60 - 20) squared: 18 m/s into it).</summary>
		internal const float Free = 20f, Breaks = 1600f;
		/// <summary>How far the beam is dented back when nearly broken.</summary>
		private const float Dent = 0.6f;
		/// <summary>The panel and its posts' mass as a share of the player car's (about 110 kg against a car's 1,300).</summary>
		private const float MassShare = 0.085f;
		/// <summary>How much of its speed a car breaking through keeps.</summary>
		private const float Keeps = 0.75f;

		internal GuardRailView View;
		internal int Index;
		internal Transform Beam;
		internal Vector3 Normal;
		internal float Toward;
		private float damage;
		private bool gone;
		private Collider ignored, own;
		private float ignoreUntil;
		/// <summary>The velocity a break now would fling the panel with (a hit sets it; a splice's knock leaves a little lift).</summary>
		private Vector3 fling = Vector3.up * 2f;

		private void OnCollisionEnter(Collision c)
		{
			try
			{
				Hit(c);
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("A guard rail hit failed: " + e.Message);
			}
		}

		private void Hit(Collision c)
		{
			Rigidbody body = c.rigidbody;
			if (gone || body == null || body.isKinematic || c.collider.GetComponentInParent<GuardRailPiece>() != null)
			{
				return;
			}
			// The body's way into the rail before the hit: the relative velocity, turned to point from the body to where it touched.
			Vector3 rv = c.relativeVelocity;
			Vector3 at = c.contactCount > 0 ? c.GetContact(0).point : transform.position;
			if (Vector3.Dot(rv, at - body.worldCenterOfMass) < 0f)
			{
				rv = -rv;
			}
			float into = Mathf.Abs(Vector3.Dot(rv, Normal));
			if (into <= Free)
			{
				return;
			}
			float mass = Mathf.Clamp(body.mass / Mathf.Max(1f, View.CarMass), 0.3f, 3f);
			fling = rv * 0.9f + Vector3.up * 6f;
			Hurt((into - Free) * (into - Free) * mass);
			fling = Vector3.up * 2f;
			if (gone)
			{
				// Through it, with most of its way: the rail gave instead of throwing it back.
				Vector3 keep = rv * Keeps;
				body.linearVelocity = new Vector3(keep.x, body.linearVelocity.y, keep.z);
				own = GetComponent<Collider>();
				ignored = c.collider;
				if (own != null && ignored != null)
				{
					Physics.IgnoreCollision(own, ignored, true);
					ignoreUntil = Time.time + 0.6f;
				}
			}
		}

		/// <summary>Adds <paramref name="amount"/> damage: dents the beam back, and at <see cref="Breaks"/> tears the panel loose.</summary>
		internal void Hurt(float amount)
		{
			if (gone)
			{
				return;
			}
			damage += amount;
			if (Beam != null)
			{
				Beam.localPosition = new Vector3(-Toward * Dent * Mathf.Clamp01(damage / Breaks), 0f, 0f);
			}
			if (damage < Breaks)
			{
				return;
			}
			Tear(fling, true);
		}

		/// <summary>
		/// Tears the panel loose, flung with <paramref name="velocity"/>: broken here (<paramref name="local"/>) by its damage, or by
		/// another machine in the room (<see cref="RailRoom"/>).
		/// </summary>
		internal void Tear(Vector3 velocity, bool local)
		{
			if (gone)
			{
				return;
			}
			gone = true;
			if (Beam != null)
			{
				Beam.localPosition = new Vector3(-Toward * Dent, 0f, 0f);
			}
			Rigidbody self = gameObject.AddComponent<Rigidbody>();
			self.mass = Mathf.Max(20f, View.CarMass * MassShare);
			self.interpolation = RigidbodyInterpolation.Interpolate;
			self.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
			// Torn loose: the posts snapped off below the ground's level go with it, but its collider is cut down to the beam.
			if (TryGetComponent(out BoxCollider box))
			{
				box.center = new Vector3(Toward * -0.15f, box.center.y + box.size.y * 0.5f - 0.55f, box.center.z);
				box.size = new Vector3(0.6f, 1.1f, box.size.z);
			}
			self.linearVelocity = velocity;
			self.angularVelocity = new Vector3(0f, (Index % 2 == 0 ? 1f : -1f) * 3f, velocity.sqrMagnitude > 9f ? 2f : 0.5f);
			View.Broke(Index, gameObject, velocity, local);
		}

		private void Update()
		{
			if (ignored != null && Time.time > ignoreUntil)
			{
				if (own != null && ignored != null)
				{
					Physics.IgnoreCollision(own, ignored, false);
				}
				ignored = null;
			}
		}
	}
}
