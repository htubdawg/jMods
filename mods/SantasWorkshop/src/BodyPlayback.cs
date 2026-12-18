using System;
using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// One state of a physics body another machine holds (Open World's <c>TrafficRoom.State</c>, cut to what a barrel needs): where it is,
	/// how it is turned and moving, stamped with the sender's own real clock.
	/// </summary>
	internal struct BodyState
	{
		public float X, Y, Z, Qx, Qy, Qz, Qw, Vx, Vy, Vz;
		/// <summary>The sender's real clock when it was sent (for the playback; each machine's own clock, not shared).</summary>
		public double Stamp;
	}

	// Copied from Open World (htubdawg/HalfGripOpenWorld, OpenWorld/src/TrafficRoom.cs, Playback, at
	// 008ce305da0c8991e85a5bee0bd0cc6b51bfc48e), unchanged but its name and the traffic's lying-still flag (a barrel always coasts on its velocity): the room's barrel is played back on the other machines as
	// Open World plays back the traffic bodies another machine holds.
	/// <summary>
	/// A stand-in's playback (the old room's, carried over): the states of a car another machine has the body of, played back a little
	/// behind the newest (<see cref="Delay"/> and however unevenly they come), smoothly between two states on the sender's clock (mapped to
	/// this machine's by the least delay seen, the playback's clock eased, never stepped, when that changes), carried on with its velocity
	/// for up to <see cref="Coast"/> past the newest if states stop coming, then held. Pure arithmetic (trafficsim checks it with drops and
	/// jitter).
	/// </summary>
	internal sealed class BodyPlayback
	{
		/// <summary>The least it plays behind the newest state (seconds): a state or two at 15 a second, so one lost is not seen.</summary>
		internal const double Delay = 0.12;
		/// <summary>The most it plays behind, however uneven the states come (seconds).</summary>
		internal const double MostDelay = 0.45;
		/// <summary>How long it carries on past the newest state with its velocity (seconds).</summary>
		internal const double Coast = 0.6;
		/// <summary>How much faster or slower than real time the playback may run to close on where it should be (so it never jumps).</summary>
		private const double Ease = 0.08;
		/// <summary>Two states this far apart (units) are a jump, not a drive between them.</summary>
		private const float Jump = 60f;

		private readonly List<BodyState> states = new List<BodyState>();
		/// <summary>The least (this machine's clock − the sender's) seen lately: the sender's clock is this machine's minus it, at the fastest delivery.</summary>
		private double lag = double.MaxValue;
		/// <summary>How much later than the fastest the states come (decaying slowly): the playback stays that far further behind.</summary>
		private double spread;
		/// <summary>The sender's clock the playback is at, and this machine's real time when it was (NaN: not started).</summary>
		private double play = double.NaN, playedAt;

		/// <summary>This machine's real time when the newest state came.</summary>
		internal double LastCame = double.NegativeInfinity;

		internal int Count => states.Count;

		internal BodyState Newest => states[states.Count - 1];

		internal void Clear()
		{
			states.Clear();
			lag = double.MaxValue;
			spread = 0.0;
			play = double.NaN;
			LastCame = double.NegativeInfinity;
		}

		/// <summary>A state came at this machine's real time <paramref name="now"/>.</summary>
		internal void Add(BodyState s, double now)
		{
			double l = now - s.Stamp;
			if (l < lag)
			{
				spread = Math.Max(0.0, spread + (lag == double.MaxValue ? 0.0 : l - lag));
				lag = l;
			}
			spread = Math.Max(spread * 0.98, l - lag);
			LastCame = Math.Max(LastCame, now);
			// In the sender's order (unreliable messages can come out of order or twice).
			int i = states.Count;
			while (i > 0 && states[i - 1].Stamp > s.Stamp)
			{
				i--;
			}
			if (i > 0 && states[i - 1].Stamp == s.Stamp)
			{
				return;
			}
			states.Insert(i, s);
			// A second of states is plenty.
			while (states.Count > 2 && Newest.Stamp - states[0].Stamp > 1.0)
			{
				states.RemoveAt(0);
			}
		}

		/// <summary>
		/// The sender's clock to play at, at this machine's real time <paramref name="now"/>: real time on from the last call, eased by at
		/// most <see cref="Ease"/> toward the fastest delivery's clock less the delay (taken at once if it is over a second off).
		/// </summary>
		internal double PlayAt(double now)
		{
			double want = now - lag - Math.Min(MostDelay, Delay + spread);
			if (double.IsNaN(play) || Math.Abs(want - play) > 1.0 || now < playedAt)
			{
				play = want;
			}
			else
			{
				double dt = now - playedAt;
				play += dt + Math.Max(-Ease * dt, Math.Min(Ease * dt, want - (play + dt)));
			}
			playedAt = now;
			return play;
		}

		/// <summary>Where the stand-in is at this machine's real time <paramref name="now"/> (call once a frame or physics step): false if no state has come.</summary>
		internal bool Sample(double now, out BodyState at)
		{
			at = default;
			if (states.Count == 0)
			{
				return false;
			}
			double t = PlayAt(now);
			if (t <= states[0].Stamp)
			{
				// Before the first state (just started, or an older one may still come): it, moved back along its velocity, so an older
				// state coming late lands where the car is drawn.
				at = states[0];
				float back = (float)Math.Max(-Coast, t - at.Stamp);
				at.X += at.Vx * back;
				at.Y += at.Vy * back;
				at.Z += at.Vz * back;
				at.Stamp = t;
				return true;
			}
			for (int i = 1; i < states.Count; i++)
			{
				if (t <= states[i].Stamp)
				{
					BodyState a = states[i - 1], b = states[i];
					double span = b.Stamp - a.Stamp;
					float u = span > 1e-6 ? (float)((t - a.Stamp) / span) : 1f;
					float jx = b.X - a.X, jz = b.Z - a.Z;
					// Further apart than any car goes between two states (the highway's wrap, a body put down elsewhere): a step, not a
					// glide across the map.
					at = jx * jx + jz * jz > Jump * Jump ? (u < 0.5f ? a : b) : Lerp(a, b, u);
					at.Stamp = t;
					return true;
				}
			}
			BodyState n = Newest;
			float ahead = (float)Math.Min(Coast, t - n.Stamp);
			at = n;
			at.X += n.Vx * ahead;
			at.Y += n.Vy * ahead;
			at.Z += n.Vz * ahead;
			at.Stamp = n.Stamp + ahead;
			return true;
		}

		private static BodyState Lerp(BodyState a, BodyState b, float u)
		{
			BodyState s = b;
			s.X = a.X + (b.X - a.X) * u;
			s.Y = a.Y + (b.Y - a.Y) * u;
			s.Z = a.Z + (b.Z - a.Z) * u;
			s.Vx = a.Vx + (b.Vx - a.Vx) * u;
			s.Vy = a.Vy + (b.Vy - a.Vy) * u;
			s.Vz = a.Vz + (b.Vz - a.Vz) * u;
			// The shorter way round (q and -q are the same turn), then normalised.
			float dot = a.Qx * b.Qx + a.Qy * b.Qy + a.Qz * b.Qz + a.Qw * b.Qw;
			float sgn = dot < 0f ? -1f : 1f;
			s.Qx = a.Qx * sgn + (b.Qx - a.Qx * sgn) * u;
			s.Qy = a.Qy * sgn + (b.Qy - a.Qy * sgn) * u;
			s.Qz = a.Qz * sgn + (b.Qz - a.Qz * sgn) * u;
			s.Qw = a.Qw * sgn + (b.Qw - a.Qw * sgn) * u;
			float len = (float)Math.Sqrt(s.Qx * s.Qx + s.Qy * s.Qy + s.Qz * s.Qz + s.Qw * s.Qw);
			if (len > 1e-6f)
			{
				s.Qx /= len;
				s.Qy /= len;
				s.Qz /= len;
				s.Qw /= len;
			}
			return s;
		}
	}
}
