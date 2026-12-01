using System;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// How a drawn tractor trailer hangs off the point the simulation poses it by (a car's half length behind its nose, on its line): the
	/// tractor's drive tandem trails that point at <see cref="Lead"/>, the kingpin rides <see cref="King"/> ahead of the tandem, the
	/// trailer's tandem trails the kingpin at <see cref="TrailerBase"/>. Each axle is drawn after the point ahead of it along the line between
	/// them (a tractrix, which is how an unsteered axle moves: only along its own way), so the trailer cuts inside a bend and swings round
	/// behind a swerve. <see cref="TrafficCars"/> draws by it and <c>tools/trafficsim</c> checks it keeps the trailer in its lane. Drawing
	/// only (each machine its own). No Unity types.
	/// </summary>
	internal struct TruckRig
	{
		/// <summary>The pose point ahead of the drive tandem: the nose is 5.66 m ahead of it, the pose point a car's half length behind the nose.</summary>
		internal static readonly double Lead = TruckModel.TractorEnds[1] * 3.3 - Lanes.Axle;
		/// <summary>The kingpin ahead of the drive tandem.</summary>
		internal static readonly double King = TruckModel.Kingpin[2] * 3.3;
		/// <summary>The trailer's tandem (its two axles' middle) behind the kingpin.</summary>
		internal static readonly double TrailerBase = -(TruckModel.TrailerWheels[1] + TruckModel.TrailerWheels[13]) * 0.5 * 3.3;
		/// <summary>How far back along its way from its nose the trailer's tandem is, laid out straight.</summary>
		internal static double TrailerBack => Lanes.Axle + Lead - King + TrailerBase;

		/// <summary>Whether it has been set down; the pose point, the drive tandem, the trailer's tandem (world x, z).</summary>
		public bool Set;
		public double Px, Pz, Rx, Rz, Tx, Tz;
		/// <summary>The way the tractor and the trailer face (unit), and how far the pose point moved this time.</summary>
		public double Dx, Dz, Ex, Ez, Moved;

		/// <summary>
		/// Moved on to the pose point (<paramref name="x"/>, <paramref name="z"/>) facing (<paramref name="hx"/>, <paramref name="hz"/>). First
		/// time, or after a jump of over <paramref name="jump"/> (the wrap's tunnels), set down straight along the way; true then.
		/// </summary>
		public bool Step(double x, double z, double hx, double hz, double jump = 60.0)
		{
			double hl = Math.Sqrt(hx * hx + hz * hz);
			if (hl > 1e-9)
			{
				hx /= hl;
				hz /= hl;
			}
			double d2 = Set ? (x - Px) * (x - Px) + (z - Pz) * (z - Pz) : double.MaxValue;
			bool reset = d2 > jump * jump;
			if (reset)
			{
				Rx = x - hx * Lead;
				Rz = z - hz * Lead;
				Tx = Rx + hx * (King - TrailerBase);
				Tz = Rz + hz * (King - TrailerBase);
				Set = true;
				Moved = 0.0;
			}
			else
			{
				Moved = Math.Sqrt(d2);
			}
			Px = x;
			Pz = z;
			Follow(x, z, ref Rx, ref Rz, Lead, out Dx, out Dz);
			Follow(Rx + Dx * King, Rz + Dz * King, ref Tx, ref Tz, TrailerBase, out Ex, out Ez);
			return reset;
		}

		/// <summary>
		/// The tilt for Unity's rotation about the body's crosswise axis (Euler x, degrees: positive tips the nose down, the forward axis
		/// turning toward -y) that puts a point <paramref name="back"/> behind the body's origin at <paramref name="rearY"/> with the origin at
		/// <paramref name="originY"/>. The trailer: its origin at the kingpin, its tandem on the ground. The tractor: its origin at its tandem,
		/// its steer axle <paramref name="back"/> = minus the wheelbase ahead. (The first build had the trailer's sign the wrong way round:
		/// on a grade its tandem floated, by twice the drop over its length. <c>tools/trafficsim</c> checks both.)
		/// </summary>
		internal static double Tilt(double originY, double rearY, double back)
		{
			// Turned by t about x, a point back along -z goes to y = back sin t: so sin t = (rearY - originY) / back.
			double s = Math.Max(-1.0, Math.Min(1.0, (rearY - originY) / back));
			return DetMath.Asin(s) * 180.0 / Math.PI;
		}

		/// <summary>An axle at (<paramref name="ax"/>, <paramref name="az"/>) drawn after the point (<paramref name="px"/>, <paramref name="pz"/>)
		/// <paramref name="dist"/> ahead of it, along the line between them: its new place and the way from it to the point (unit).</summary>
		internal static void Follow(double px, double pz, ref double ax, ref double az, double dist, out double ux, out double uz)
		{
			double ex = px - ax, ez = pz - az, el = Math.Sqrt(ex * ex + ez * ez);
			if (el < 1e-9)
			{
				ux = 0.0;
				uz = 1.0;
			}
			else
			{
				ux = ex / el;
				uz = ez / el;
			}
			ax = px - ux * dist;
			az = pz - uz * dist;
		}
	}
}
