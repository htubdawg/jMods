using System;
using System.Collections.Generic;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// The guard rail's broken panels in a room (the owner, 2026-12-01: "need broken guard rails to be replicated in multiplayer"). A
	/// panel only ever goes from whole to broken, so the room's state is the set of broken panels' indices (<see cref="GuardRails.Pieces"/>,
	/// the same on every machine: the layout is deterministic), and nothing needs settling: whichever machine breaks a panel (its car,
	/// or a physics traffic car it drives) tells everybody, and every machine breaks it too. The dents short of a break stay each
	/// machine's own; so do the debris' flights (each machine flings its copy with the breaker's velocity and lets its own physics
	/// play it).
	///
	/// A machine that joins late (or builds its world late) says Hello to the host, which hears every break, and is sent them all; the
	/// host passes on each break new to it, so one on its way to the host as the Hello was answered still reaches the joiner.
	/// Every message carries the race's seed, so one from a race before is dropped. Alone nothing is sent.
	///
	/// No Unity types (<c>tools/railsim</c> drives it).
	/// </summary>
	internal sealed class RailRoom
	{
		/// <summary>The first byte of every guard rail message (never an <see cref="EventRoom.Version"/>, <see cref="DeerRoom.Tag"/> nor <see cref="TrafficRoom.Tag"/>).</summary>
		internal const byte Tag = 0x5A;

		/// <summary>The messages' layout. Raise it with any change to what they carry.</summary>
		internal const byte Version = 1;

		/// <summary>The most panels in one answer to a Hello (12 bytes of header, 4 a panel: under the network's 3,800 bytes).</summary>
		private const int PerMessage = 900;

		private enum Msg : byte
		{
			/// <summary>One panel broken: its index and the debris' velocity (three floats, the scene's axes).</summary>
			Broke = 1,
			/// <summary>A late machine asks the host for every break so far.</summary>
			Hello = 2,
			/// <summary>The host's answer: a list of broken panels.</summary>
			All = 3,
		}

		/// <summary>How the room's messages go (the game's network, or a pretend one).</summary>
		internal interface ILink
		{
			bool InRoom { get; }

			bool IsHost { get; }

			void ToHost(byte[] data);

			void ToAll(byte[] data);

			void ToOne(ulong to, byte[] data);
		}

		/// <summary>A panel another machine broke, for the view to tear loose (the debris' velocity, zero for an old break).</summary>
		internal struct Break
		{
			public int Index;
			public float Vx, Vy, Vz;
		}

		internal readonly int Seed;
		private readonly ILink link;
		private readonly HashSet<int> broken = new HashSet<int>();
		private readonly List<Break> fresh = new List<Break>();

		internal RailRoom(int seed, ILink link)
		{
			Seed = seed;
			this.link = link;
		}

		/// <summary>How many panels are broken in this race, as far as this machine knows.</summary>
		internal int Count => broken.Count;

		internal bool IsBroken(int index)
		{
			return broken.Contains(index);
		}

		/// <summary>This machine broke panel <paramref name="index"/>: everybody is told (once).</summary>
		internal void Broke(int index, float vx, float vy, float vz)
		{
			if (!broken.Add(index) || !link.InRoom)
			{
				return;
			}
			byte[] data = Header(Msg.Broke, 4 + 12);
			int at = 7;
			Put(data, ref at, index);
			Put(data, ref at, BitConverter.SingleToInt32Bits(vx));
			Put(data, ref at, BitConverter.SingleToInt32Bits(vy));
			Put(data, ref at, BitConverter.SingleToInt32Bits(vz));
			link.ToAll(data);
		}

		/// <summary>Asks the host for every break so far (a machine not the host, in a room, once its rail is ready).</summary>
		internal void Hello()
		{
			if (link.InRoom && !link.IsHost)
			{
				link.ToHost(Header(Msg.Hello, 0));
			}
		}

		/// <summary>The panels other machines broke since the last call, in the order heard (null if none).</summary>
		internal List<Break> TakeFresh()
		{
			if (fresh.Count == 0)
			{
				return null;
			}
			List<Break> list = new List<Break>(fresh);
			fresh.Clear();
			return list;
		}

		/// <summary>Reads one message (a malformed one, or one from another race, is dropped).</summary>
		internal void Receive(ulong from, byte[] data)
		{
			if (data == null || data.Length < 7 || data[0] != Tag || data[1] != Version)
			{
				return;
			}
			int at = 3;
			if (Get(data, ref at) != Seed)
			{
				return;
			}
			switch ((Msg)data[2])
			{
				case Msg.Broke:
					if (data.Length >= 7 + 16)
					{
						int index = Get(data, ref at);
						float vx = BitConverter.Int32BitsToSingle(Get(data, ref at));
						float vy = BitConverter.Int32BitsToSingle(Get(data, ref at));
						float vz = BitConverter.Int32BitsToSingle(Get(data, ref at));
						// The host passes on every break new to it: a player who said Hello while this one was on its way to the host
						// (and so was never sent it by the breaker) gets it so.
						if (Heard(index, vx, vy, vz) && link.IsHost)
						{
							link.ToAll(data);
						}
					}
					break;
				case Msg.Hello:
					if (link.IsHost)
					{
						Answer(from);
					}
					break;
				case Msg.All:
					while (at + 4 <= data.Length)
					{
						Heard(Get(data, ref at), 0f, 0f, 0f);
					}
					break;
			}
		}

		/// <summary>Panel <paramref name="index"/> broken by another machine: true if it was news here.</summary>
		private bool Heard(int index, float vx, float vy, float vz)
		{
			if (index < 0 || !broken.Add(index))
			{
				return false;
			}
			fresh.Add(new Break { Index = index, Vx = vx, Vy = vy, Vz = vz });
			return true;
		}

		/// <summary>Every break so far to <paramref name="to"/>, in pieces, in index order.</summary>
		private void Answer(ulong to)
		{
			List<int> all = new List<int>(broken);
			all.Sort();
			for (int start = 0; start < all.Count; start += PerMessage)
			{
				int n = Math.Min(PerMessage, all.Count - start);
				byte[] data = Header(Msg.All, n * 4);
				int at = 7;
				for (int k = 0; k < n; k++)
				{
					Put(data, ref at, all[start + k]);
				}
				link.ToOne(to, data);
			}
		}

		private byte[] Header(Msg type, int body)
		{
			byte[] data = new byte[7 + body];
			data[0] = Tag;
			data[1] = Version;
			data[2] = (byte)type;
			int at = 3;
			Put(data, ref at, Seed);
			return data;
		}

		private static void Put(byte[] data, ref int at, int v)
		{
			data[at++] = (byte)v;
			data[at++] = (byte)(v >> 8);
			data[at++] = (byte)(v >> 16);
			data[at++] = (byte)(v >> 24);
		}

		private static int Get(byte[] data, ref int at)
		{
			int v = data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24;
			at += 4;
			return v;
		}

		// ---- the network's thread ----------------------------------------------------------------------------------

		/// <summary>Guard rail messages come on the network's thread or the main one: held here until the rail reads them each frame.</summary>
		private static readonly List<(ulong from, byte[] data)> inbox = new List<(ulong, byte[])>();

		/// <summary>The most messages held unread (a world not built yet reads none): the oldest go.</summary>
		private const int InboxMost = 4096;

		internal static void Received(ulong from, byte[] data)
		{
			lock (inbox)
			{
				if (inbox.Count >= InboxMost)
				{
					inbox.RemoveAt(0);
				}
				inbox.Add((from, data));
			}
		}

		/// <summary>The messages come since the last call, in the order they came (null if none).</summary>
		internal static List<(ulong from, byte[] data)> Take()
		{
			lock (inbox)
			{
				if (inbox.Count == 0)
				{
					return null;
				}
				List<(ulong, byte[])> list = new List<(ulong, byte[])>(inbox);
				inbox.Clear();
				return list;
			}
		}
	}
}
