using System;
using System.Collections.Generic;
using System.Linq;

namespace HalfGripSlapPack
{
	// No Unity state or random globals: the same field is used by the renderer and tests.
	// Water, slush and snow persist between impacts. The rubber squeegees water away and
	// plows snow/slush ahead of it, leaving ridges where each stroke turns around.
	/// <summary>Simulates persistent deposits, melting and rubber-blade clearing without Unity state.</summary>
	internal sealed class WindshieldWeatherState
	{
		internal const int Width = 160, Height = 80;
		internal readonly float[] Water = new float[Width * Height], Snow = new float[Width * Height];
		/// <summary>Wet, translucent half-melted snow: heavier than water, more mobile than packed snow.</summary>
		internal readonly float[] Slush = new float[Width * Height];
		internal readonly float[] Impact = new float[Width * Height];
		/// <summary>Persistent droplet relief, independent of the clamped water quantity.</summary>
		internal readonly float[] Relief = new float[Width * Height];
		internal readonly bool[] Inside = new bool[Width * Height];
		internal readonly float MinX, MinY, SpanX, SpanY;
		private readonly float[][] angles = { new float[Width * Height], new float[Width * Height] };
		private readonly float[][] margins = { new float[Width * Height], new float[Width * Height] };
		private readonly float[] waterNext = new float[Width * Height], snowNext = new float[Width * Height], reliefNext = new float[Width * Height];
		private readonly float[] slushNext = new float[Width * Height];
		private readonly float[] deposition = new float[Width * Height];
		/// <summary>Per-pixel snow melt rate: the defroster warms the bottom of the glass first.</summary>
		private readonly float[] melt = new float[Width * Height];
		/// <summary>Radial band of each blade that a pixel belongs to, or -1 outside the blade's reach.</summary>
		private readonly int[][] bands = { new int[Width * Height], new int[Width * Height] };
		private readonly bool[] swept = new bool[Width * Height];
		/// <summary>Glass pixels within reach of either blade, and of each blade: the only ones a wipe can touch.</summary>
		private readonly int[] reachable;
		private readonly int[][] reach = new int[2][];
		private readonly float[][] carriedSnow = { new float[Bands], new float[Bands] }, carriedSlush = { new float[Bands], new float[Bands] };
		private readonly float[][] spilledSnow = { new float[Bands], new float[Bands] }, spilledSlush = { new float[Bands], new float[Bands] };
		private readonly int[][] ahead = { new int[Bands], new int[Bands] };
		private readonly WiperGeometry[] blades;
		private readonly Random random = new Random(4093);
		private double rainDrops, snowDrops, washerDrops;
		private const int Bands = 48;
		/// <summary>Depth of each strip ahead of the rubber that receives the plowed load, in blade half-widths.</summary>
		private const float PlowBand = 2.5f;
		/// <summary>Snow melt rates (1/s): everywhere, plus the defroster's extra warmth at the bottom edge.</summary>
		internal const float MeltBase = 0.004f, MeltDefrost = 0.03f;
		/// <summary>Rate (1/s) at which slush thaws into runoff water.</summary>
		internal const float SlushThaw = 0.02f;
		/// <summary>Invalidates cached optics only after a simulation change.</summary>
		internal uint Revision { get; private set; }

		internal WindshieldWeatherState(IReadOnlyList<PanePoint> opening)
		{
			MinX = opening.Min(p => p.X); MinY = opening.Min(p => p.Y);
			SpanX = opening.Max(p => p.X) - MinX; SpanY = opening.Max(p => p.Y) - MinY;
			blades = new[] { new WiperGeometry(opening, false), new WiperGeometry(opening, true) };
			for (int y = 0; y < Height; y++)
				for (int x = 0; x < Width; x++)
				{
					int k = y * Width + x; PanePoint p = Point(x, y);
					deposition[k] = 1 + 0.3f * (float)(Math.Sin(x * 0.19) * Math.Cos(y * 0.23));
					melt[k] = MeltBase + MeltDefrost * (float)Math.Exp(-5.0 * y / (Height - 1));
					Inside[k] = true;
					for (int i = 0; i < opening.Count; i++)
					{
						PanePoint a = opening[i], b = opening[(i + 1) % opening.Count];
						if ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X) < 0) Inside[k] = false;
					}
					for (int i = 0; i < 2; i++)
					{
						float dx = p.X - blades[i].Pivot.X, dy = p.Y - blades[i].Pivot.Y;
						double radius = Math.Sqrt(dx * dx + dy * dy);
						bool reached = blades[i].SweepAt(p, out float sweep);
						angles[i][k] = reached ? sweep : -10;
						margins[i][k] = (float)(Math.Atan2(SpanX * 0.01125, Math.Max(radius, 0.001)) * 180 / Math.PI / WiperGeometry.TravelDegrees);
						double inner = blades[i].InnerDistance, outer = blades[i].OuterDistance;
						bands[i][k] = reached ? Math.Min(Bands - 1, Math.Max(0, (int)((radius - inner) / Math.Max(0.0001, outer - inner) * Bands))) : -1;
					}
				}
			reachable = Enumerable.Range(0, Width * Height).Where(k => Inside[k] && (bands[0][k] >= 0 || bands[1][k] >= 0)).ToArray();
			for (int i = 0; i < 2; i++) { int blade = i; reach[i] = reachable.Where(k => bands[blade][k] >= 0).ToArray(); }
		}

		internal PanePoint Point(int x, int y) => new PanePoint(MinX + (x + 0.5f) / Width * SpanX, MinY + (y + 0.5f) / Height * SpanY);
		internal static float Unit(float x) => float.IsNaN(x) || float.IsInfinity(x) ? 0 : Math.Max(0, Math.Min(1, x));

		// Relative air, in glass-plane units/sec, includes gravity along the tilted glass.
		// Slush is heavier and moves much more slowly than water. Off-glass flow drains.
		internal void Deposit(float dt, float rain, float snow, float impactSpeed, float flowX, float flowY, bool washing, float washerFraction = 1)
		{
			if (!(dt > 0) || float.IsInfinity(dt)) return;
			rain = Unit(rain); snow = Unit(snow);
			if (float.IsNaN(impactSpeed) || float.IsInfinity(impactSpeed)) impactSpeed = 0;
			if (float.IsNaN(flowX) || float.IsInfinity(flowX)) flowX = 0;
			if (float.IsNaN(flowY) || float.IsInfinity(flowY)) flowY = 0;
			// This is adhered water, not airborne rain. Unbounded air-to-surface
			// coupling can drain the glass faster than rain replenishes it on a
			// favorable heading. Bound runoff without changing its direction.
			double flowSpeed = Math.Sqrt((double)flowX * flowX + (double)flowY * flowY);
			if (flowSpeed > 0.025)
			{
				float scale = (float)(0.025 / flowSpeed);
				flowX *= scale; flowY *= scale;
			}
			float total = rain + snow;
			if (total > 1) { rain /= total; snow /= total; }
			float exposure = 1 + Math.Min(2, Math.Max(0, impactSpeed) / 35);
			float dx = flowX * dt / SpanX * Width, dy = flowY * dt / SpanY * Height;
			// Impact exposure adds incoming water. It must not also act as a
			// speed-dependent dryer; runoff already accounts for air movement.
			float waterKeep = (float)Math.Exp(-dt * 0.012);
			float snowKeep = (float)Math.Exp(-dt * 0.003);
			float reliefKeep = (float)Math.Exp(-dt * 0.12);
			var waterDrift = new Drift(-dx, -dy);
			var snowDrift = new Drift(-dx * 0.07f, -dy * 0.07f);
			// Slush is wet enough to sag down the glass, but far more slowly than free water.
			var slushDrift = new Drift(-dx * 0.25f, -dy * 0.25f);
			float rainFilm = rain * exposure * dt * 0.08f;
			float snowFilm = snow * exposure * dt * 0.12f;
			float soak = 0.03f * dt;
			for (int y = 0; y < Height; y++)
				for (int x = 0; x < Width; x++)
				{
					int k = y * Width + x;
					if (!Inside[k]) continue;
					float water = Sample(Water, x, y, waterDrift) * waterKeep;
					float packed = Sample(Snow, x, y, snowDrift) * snowKeep;
					float slush = Sample(Slush, x, y, slushDrift);
					// The defroster and soaking rain melt snow into slush; slush thaws into
					// runoff. Fresh snow settling on a wet film turns to slush as it lands.
					float melted = packed * Math.Min(1, dt * melt[k] + soak * Math.Min(1, water + rain));
					float thawed = slush * Math.Min(1, dt * SlushThaw);
					float wet = Math.Min(1, water * 2);
					float film = snowFilm * deposition[k];
					snowNext[k] = Math.Min(1, packed - melted + film * (1 - wet));
					slushNext[k] = Math.Min(1, slush + melted - thawed + film * wet);
					waterNext[k] = Math.Min(1, water + thawed + rainFilm * deposition[k]);
					reliefNext[k] = waterNext[k] > 0.001f ? Sample(Relief, x, y, waterDrift) * reliefKeep : 0;
					Impact[k] = Math.Max(0, Impact[k] - dt * 4);
				}
			Array.Copy(waterNext, Water, Water.Length); Array.Copy(snowNext, Snow, Snow.Length);
			Array.Copy(slushNext, Slush, Slush.Length); Array.Copy(reliefNext, Relief, Relief.Length);
			rainDrops += rain * exposure * 85 * dt;
			snowDrops += snow * exposure * 55 * dt;
			while (rainDrops >= 1) { rainDrops--; Splat(random.Next(Width), random.Next(Height), false); }
			while (snowDrops >= 1) { snowDrops--; Splat(random.Next(Width), random.Next(Height), true); }
			if (washing)
			{
				washerDrops += 100 * dt * Unit(washerFraction);
				while (washerDrops >= 1)
				{
					washerDrops--;
					int blade = random.Next(2), drop = random.Next(6);
					PanePoint p = WasherSpray.Point(blades[blade].Pivot, blades[blade].Radius, SpanX, blade == 0, drop, 1);
					Splat((int)((p.X - MinX) / SpanX * Width), (int)((p.Y - MinY) / SpanY * Height), false);
				}
			}
			unchecked { Revision++; }
		}

		private readonly struct Drift
		{
			internal readonly int X, Y;
			internal readonly float A, B, C, D;
			internal Drift(float x, float y)
			{
				X = (int)Math.Floor(x); Y = (int)Math.Floor(y);
				float fx = x - X, fy = y - Y;
				A = (1 - fx) * (1 - fy); B = fx * (1 - fy); C = (1 - fx) * fy; D = fx * fy;
			}
		}
		private float Sample(float[] field, int x, int y, Drift drift)
		{
			int ix = x + drift.X, iy = y + drift.Y;
			if (ix >= 0 && iy >= 0 && ix + 1 < Width && iy + 1 < Height)
			{
				int k = iy * Width + ix;
				return field[k] * drift.A + field[k + 1] * drift.B + field[k + Width] * drift.C + field[k + Width + 1] * drift.D;
			}
			return At(field, ix, iy) * drift.A + At(field, ix + 1, iy) * drift.B
				+ At(field, ix, iy + 1) * drift.C + At(field, ix + 1, iy + 1) * drift.D;
		}
		private float At(float[] field, int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? 0 : field[y * Width + x];

		private void Splat(int cx, int cy, bool snow)
		{
			// Flakes vary in size; drops keep their fixed footprint.
			float radius = snow ? 1.3f + (float)random.NextDouble() * 1.5f : 2.5f;
			int extent = (int)Math.Ceiling(radius);
			int center = Math.Max(0, Math.Min(Height - 1, cy)) * Width + Math.Max(0, Math.Min(Width - 1, cx));
			// A flake landing on a wet patch soaks through and becomes slush.
			float[] target = snow ? (Water[center] > 0.3f ? Slush : Snow) : Water;
			for (int y = cy - extent; y <= cy + extent; y++)
				for (int x = cx - extent; x <= cx + extent; x++)
				{
					if (x < 0 || y < 0 || x >= Width || y >= Height) continue;
					int k = y * Width + x; if (!Inside[k]) continue;
					float r = ((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (radius * radius);
					if (r >= 1) continue;
					target[k] = Math.Min(1, target[k] + (1 - r) * (snow ? 0.5f : 0.7f));
					if (!snow) Relief[k] = Math.Min(2, Relief[k] + (1 - r) * 0.8f);
					Impact[k] = 1;
				}
		}

		/// <summary>
		/// Clears water under the rubber and plows snow/slush into the strip just ahead of each blade.
		/// The next push picks the load up again, so it travels with the blade and is left as a ridge
		/// where the stroke turns around: beyond the top of the sweep and below the parked blades.
		/// </summary>
		internal void Wipe(float previous, float current)
		{
			if (Math.Abs(current - previous) < 0.000001f) return; // Parked blades never clear remotely.
			float lo = Math.Min(previous, current), hi = Math.Max(previous, current);
			bool rising = current > previous;
			for (int i = 0; i < 2; i++)
			{
				Array.Clear(carriedSnow[i], 0, Bands); Array.Clear(carriedSlush[i], 0, Bands);
				Array.Clear(spilledSnow[i], 0, Bands); Array.Clear(spilledSlush[i], 0, Bands);
			}
			foreach (int k in reachable) swept[k] = false;
			foreach (int k in reachable)
			{
				for (int i = 0; i < 2; i++)
					if (angles[i][k] >= lo - margins[i][k] && angles[i][k] <= hi + margins[i][k])
					{
						int band = bands[i][k];
						carriedSnow[i][band] += Snow[k]; carriedSlush[i][band] += Slush[k];
						Water[k] = 0; Snow[k] = 0; Slush[k] = 0; Impact[k] = 0; Relief[k] = 0; swept[k] = true; break;
					}
			}
			// The load lands in the strip just ahead of the rubber. What a full pixel cannot hold
			// spills into the next strip; beyond that, or past the edge of the glass, it falls off.
			Plow(lo, hi, rising, 0, carriedSnow, carriedSlush, spilledSnow, spilledSlush);
			Plow(lo, hi, rising, 1, spilledSnow, spilledSlush, null, null);
			unchecked { Revision++; }
		}

		/// <summary>Spreads each radial band's load evenly over the unswept pixels of one strip ahead of the blade.</summary>
		private void Plow(float lo, float hi, bool rising, int strip, float[][] snow, float[][] slush, float[][] spillSnow, float[][] spillSlush)
		{
			for (int i = 0; i < 2; i++)
			{
				Array.Clear(ahead[i], 0, Bands);
				foreach (int k in reach[i])
					if (!swept[k] && Ahead(i, k, lo, hi, rising, strip)) ahead[i][bands[i][k]]++;
			}
			for (int i = 0; i < 2; i++)
				foreach (int k in reach[i])
				{
					if (swept[k] || !Ahead(i, k, lo, hi, rising, strip)) continue;
					int band = bands[i][k]; float share = 1f / ahead[i][band];
					float addSnow = snow[i][band] * share, addSlush = slush[i][band] * share;
					float roomSnow = 1 - Snow[k], roomSlush = 1 - Slush[k];
					Snow[k] = Math.Min(1, Snow[k] + addSnow); Slush[k] = Math.Min(1, Slush[k] + addSlush);
					if (spillSnow == null) continue;
					spillSnow[i][band] += Math.Max(0, addSnow - roomSnow); spillSlush[i][band] += Math.Max(0, addSlush - roomSlush);
				}
		}

		/// <summary>
		/// Lists two triangles for every packed pixel, indexing a (Width + 1) × (Height + 1) grid of pixel
		/// corners (row-major, bottom row first). Returns the number of packed pixels.
		/// </summary>
		internal int PackedTriangles(List<int> triangles)
		{
			triangles.Clear();
			int count = 0;
			for (int y = 0; y < Height; y++)
				for (int x = 0; x < Width; x++)
				{
					int k = y * Width + x;
					if (!Inside[k] || !WindshieldWeatherOptics.Packed(Snow[k], Slush[k], WindshieldWeatherOptics.Threshold(k))) continue;
					int a = y * (Width + 1) + x, b = a + 1, c = a + Width + 1, d = c + 1;
					triangles.Add(a); triangles.Add(c); triangles.Add(b);
					triangles.Add(b); triangles.Add(c); triangles.Add(d);
					count++;
				}
			return count;
		}

		/// <summary>True for a pixel in strip <paramref name="strip"/> (0 nearest) beyond blade <paramref name="i"/>'s leading edge.</summary>
		private bool Ahead(int i, int k, float lo, float hi, bool rising, int strip)
		{
			if (bands[i][k] < 0) return false;
			float angle = angles[i][k], margin = margins[i][k];
			float near = margin * (1 + PlowBand * strip), far = margin * (1 + PlowBand * (strip + 1));
			return rising ? angle > hi + near && angle <= hi + far : angle < lo - near && angle >= lo - far;
		}
	}
}
