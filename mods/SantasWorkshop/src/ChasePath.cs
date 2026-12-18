using System.Collections.Generic;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Unity view of the driven course: signed, unrolled distance from the start stripe along the loops and roads.</summary>
	internal sealed class ChasePath
	{
		private readonly List<Vector3> nominal;
		internal LoopCourse Course { get; }

		/// <summary>The hint for projections that have no history of their own: set to the truck each tick.</summary>
		internal float Reference { get; set; }

		/// <summary>Distance of the finish stripe, infinity until the last exit is taken.</summary>
		internal float Finish => Course.Finish;

		internal ChasePath(LoopCourse course, List<Vector3> nominalSamples)
		{
			Course = course;
			nominal = nominalSamples;
		}

		internal bool UsesSamples(List<Vector3> points) => ReferenceEquals(nominal, points);

		internal (Vector3 Point, Vector3 Forward) Sample(float distance, float lane = 0f, LoopCourse.RewardTowRoute tow = default)
		{
			var (x, z, fx, fz) = Course.Sample(distance, tow);
			Vector3 forward = new Vector3(fx, 0f, fz);
			return (new Vector3(x, 0f, z) + Vector3.Cross(Vector3.up, forward) * lane, forward);
		}

		internal PhaseFlight[] PlanFlights(TowRules.FlightPickup?[] pickups, float grid, float duration)
		{
			var flights = new PhaseFlight[TowRules.TransferSlots];
			for (int slot = 0; slot < pickups.Length; slot++)
			{
				if (pickups[slot] is { } pickup)
				{
					flights[slot] = PlanFlight(pickup, grid, slot, duration);
				}
			}
			PhaseFlight.Separate(flights, duration);
			return flights;
		}

		internal PhaseFlight PlanFlight(TowRules.FlightPickup pickup, float grid, int slot, float duration)
		{
			var spot = TowRules.TransferSlot(TowRules.AirApproach(grid), slot);
			var (point, forward) = Sample(spot.Distance, spot.Lane);
			return new PhaseFlight(pickup, point, forward, duration);
		}

		internal float Project(Vector3 position) => Course.Project(position.x, position.z, Reference);

		internal float Project(Vector3 position, float near) => Course.Project(position.x, position.z, near);

		/// <summary>A fixed spot on one leg, as the distance nearest a hint, or NaN until that leg is on the drive.</summary>
		internal float Unrolled(int leg, float local, float near) => Course.Unrolled(leg, local, near);

		internal static (Vector3 Point, Vector3 Forward) OnLeg(int leg, float local, float lane = 0f)
		{
			CourseLeg road = CourseLayout.Legs[leg];
			var (x, z) = road.Point(local);
			var (ax, az) = road.Point(local - 3f);
			var (bx, bz) = road.Point(local + 3f);
			Vector3 forward = new Vector3(bx - ax, 0f, bz - az).normalized;
			return (new Vector3(x, 0f, z) + Vector3.Cross(Vector3.up, forward) * lane, forward);
		}
	}
}
