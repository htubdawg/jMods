using System;

namespace HalfGripSlapPack
{
	// Motor samples are cheap. Accumulate their actual traversed range without touching the
	// field, then run one field pass/upload on every Nth rendered frame. A fixed-time interval
	// lands on an irregular frame pattern (every 7th or 8th frame at 144 FPS), which reads as
	// judder; a whole number of frames keeps the snow in step with the picture.
	/// <summary>Batches deposition and sampled blade paths into a field update every whole number of frames (about 40 per second).</summary>
	internal sealed class WindshieldWeatherClock
	{
		/// <summary>Wanted field updates per second; the frame stride is the nearest whole number of frames to it.</summary>
		internal const double TargetRate = 40;
		private double elapsed, washing, frameSeconds, smoothedFrame;
		private int frames, stride;
		private float low = 1, high;
		private float start = float.NaN, end;
		private bool firstRising, lastRising;
		private int reversals;

		internal void Record(float seconds, float previous, float current, bool washer)
		{
			if (!(seconds > 0) || float.IsInfinity(seconds)) return;
			frameSeconds += seconds; elapsed += seconds;
			if (washer) washing += seconds;
			if (Math.Abs(current - previous) < 0.000001f) return;
			low = Math.Min(low, Math.Min(previous, current));
			high = Math.Max(high, Math.Max(previous, current));
			bool rising = current > previous;
			if (float.IsNaN(start)) { start = previous; firstRising = lastRising = rising; }
			else if (rising != lastRising) { reversals++; lastRising = rising; }
			end = current;
		}

		/// <summary>Frames between field updates at the current frame rate.</summary>
		internal int Stride => Math.Max(1, stride);

		internal bool TryStep(out float seconds, out float washerFraction, out float from, out float to)
		{
			bool due = TryStep(out seconds, out washerFraction, out float first, out float turn, out float last);
			from = Math.Min(first, Math.Min(turn, last)); to = Math.Max(first, Math.Max(turn, last));
			return due;
		}

		/// <summary>
		/// Like the range form, but keeps the blade's direction: it moved from <paramref name="first"/> to
		/// <paramref name="turn"/> and then back to <paramref name="last"/>. A stroke lasts far longer than
		/// one step, so a step holds at most one reversal. All three are equal while parked.
		/// Call once per rendered frame, after that frame's samples.
		/// </summary>
		internal bool TryStep(out float seconds, out float washerFraction, out float first, out float turn, out float last)
		{
			seconds = washerFraction = first = turn = last = 0;
			if (!(frameSeconds > 0)) return false; // No time passed: paused, or already called this frame.
			smoothedFrame = smoothedFrame > 0 ? smoothedFrame + (Math.Min(frameSeconds, 0.25) - smoothedFrame) * 0.05 : Math.Min(frameSeconds, 0.25);
			frameSeconds = 0;
			// Change the stride only on a clear change of frame rate, so it does not flicker between two values.
			double ideal = 1 / (TargetRate * smoothedFrame);
			if (stride == 0 || Math.Abs(ideal - stride) > 0.75) stride = Math.Max(1, (int)Math.Round(ideal));
			if (++frames < stride) return false;
			frames = 0;
			// No catch-up loop after a hitch. Bound weather work and discard excess
			// weather time, while the motor still advances through the complete frame.
			seconds = (float)Math.Min(elapsed, 0.25);
			washerFraction = (float)(washing / elapsed);
			if (high > low)
			{
				first = start; last = end;
				turn = firstRising ? high : low;
				// Only a hitch packs several reversals into one step: cover the whole range.
				if (reversals > 1) { first = low; turn = high; }
			}
			elapsed = washing = 0; low = 1; high = 0; start = float.NaN; reversals = 0;
			return true;
		}
	}

	internal static class WindshieldWeatherOptics
	{
		/// <summary>Cover threshold used where no pixel is given; per-pixel thresholds spread from 0.35 to 0.6.</summary>
		internal const float PackedCover = 0.45f;
		/// <summary>Strength of a dusting below the threshold: at most about a quarter opacity.</summary>
		internal const float DustAlpha = 0.55f;

		/// <summary>Fixed grain in [0, 1] for field pixel <paramref name="k"/>, shared by the colors and the depth mask.</summary>
		internal static float Grain(int k)
		{
			uint h = unchecked((uint)k * 2654435761u); h ^= h >> 15; h = unchecked(h * 2246822519u); h ^= h >> 13;
			return (h & 0xFFFF) / 65535f;
		}

		/// <summary>Per-pixel packing threshold, so snow fills in as hard speckles rather than in smooth waves.</summary>
		internal static float Threshold(int k) => 0.35f + 0.25f * Grain(k);

		/// <summary>
		/// Visual cover of the frozen layers. Every pixel is either packed (exactly 1, fully opaque and written
		/// into depth) or a light dusting. Anything drawn later behind the glass, such as transparent ice, tree
		/// sprites or rain, passes the depth test only where the cover is light, so it can never show through
		/// snow that looks solid.
		/// </summary>
		internal static float Cover(float snow, float slush = 0, float threshold = PackedCover)
		{
			float cover = 1 - (1 - WindshieldWeatherState.Unit(snow * 1.4f)) * (1 - WindshieldWeatherState.Unit(slush) * 0.9f);
			return cover >= threshold ? 1 : cover * DustAlpha;
		}

		/// <summary>True where the frozen layers fully hide the scene behind the glass.</summary>
		internal static bool Packed(float snow, float slush, float threshold = PackedCover) => Cover(snow, slush, threshold) >= 1;

		/// <summary>Keeps at least half of water obscuration while retaining full snow/slush cover.</summary>
		internal static float RefractionFloor(float water, float snow, float strength = 1, float slush = 0, float threshold = PackedCover) =>
			1 - (1 - Opacity(water, 0, strength) * 0.5f) * (1 - Cover(snow, slush, threshold));

		internal static float Opacity(float water, float snow, float strength = 1, float slush = 0, float threshold = PackedCover)
		{
			float film = WindshieldWeatherState.Unit(water) * 5 * strength;
			float waterOpacity = film / (1 + film);
			return 1 - (1 - waterOpacity) * (1 - Cover(snow, slush, threshold));
		}
	}
}
