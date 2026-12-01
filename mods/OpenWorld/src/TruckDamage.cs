using System;
using HarmonyLib;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// A physics truck under the game's weapons (the owner, 2026-12-01: "obviously we need gun damage. The trailer will take no damage, the cab
	/// will have double HP as a regular car"; "dont forget the shootable wheels").
	///
	/// <para>Damage: every weapon of the game's (guns, rockets, blasts, the ram, the spike, crashes) looks for an <see cref="EnemyController"/>
	/// on what it hits and calls its <c>TakeDamage</c>, which <see cref="TrafficDamagePatch"/> already takes over for the traffic's cars (they
	/// are the enemy car). So the cab (only the cab: the trailer has none and takes no damage) carries an <see cref="EnemyController"/> too,
	/// switched off with its setup skipped (<see cref="TruckEnemyAwakePatch"/>: it reads the enemy car's controller, which a truck hasn't),
	/// and its hits go through the same patch to <see cref="TruckBody.Damage"/>: no kill counted, a stand-in's sent to the machine with the
	/// bodies. Nothing else in the game breaks on a bare one: what lists every enemy car (the debug tools) or meets one on a hit reads only
	/// its name, <c>alive</c>, <c>canMove</c> or its rigidbody, and the race's own lists never hold it.</para>
	///
	/// <para>The tyres: the game's guns test a shot against the enemy cars' tyres before anything else (<see cref="CarTireDamage.Seen"/>),
	/// a tyre hit bursting it instead of hurting the car. A truck's eighteen are tested there too, by the same shape (an ellipsoid the tyre's
	/// radius round and half its width across); the nearest along the shot, nearer than what else it hits, bursts
	/// (<see cref="TruckBody.ShootTyre"/>) and that shot does nothing more (<see cref="TruckShotPatch"/>). Trailer tyres too: they are wheels,
	/// not the trailer's body.</para>
	/// </summary>
	internal static class TruckDamage
	{
		/// <summary>A shot a truck's tyre took this frame: no damage from it to what it would have hit behind.</summary>
		private static Ray swallowed;
		private static int swallowedFrame = -1;

		/// <summary>The truck tyre nearest along <paramref name="shot"/> within <paramref name="reach"/> burst; true if one was.</summary>
		internal static bool Tyre(Ray shot, float reach, out float distance)
		{
			distance = reach;
			TruckBody best = null;
			int wheel = -1;
			foreach (TruckBody b in TruckBody.Live)
			{
				if (b != null && b.TyreAlong(shot, distance, out int w, out float d))
				{
					best = b;
					wheel = w;
					distance = d;
				}
			}
			if (best == null)
			{
				return false;
			}
			best.ShootTyre(wheel, shot.GetPoint(distance), true);
			swallowed = shot;
			swallowedFrame = Time.frameCount;
			return true;
		}

		/// <summary>Whether <paramref name="shot"/> burst a truck's tyre this frame.</summary>
		internal static bool Swallowed(Ray shot)
		{
			return swallowedFrame == Time.frameCount && swallowed.origin == shot.origin && swallowed.direction == shot.direction;
		}
	}

	/// <summary>The enemy car's setup skipped on a truck's cab (it would read the enemy car's controller, which a truck hasn't).</summary>
	[HarmonyPatch(typeof(EnemyController), "Awake")]
	internal static class TruckEnemyAwakePatch
	{
		private static bool Prefix(EnemyController __instance)
		{
			return __instance == null || !__instance.TryGetComponent(out TruckPart _);
		}
	}

	/// <summary>
	/// The guns' tyre test: after the enemy cars' tyres, the trucks' (a shot can't pass a truck's tyre to hit what is behind it). A truck's
	/// tyres sit inside its cab's box and below its trailer's: one is taken up to a tyre's width past where the shot meets a box.
	/// </summary>
	[HarmonyPatch(typeof(CarTireDamage), nameof(CarTireDamage.Seen))]
	internal static class TruckTyrePatch
	{
		/// <summary>How far past the hit a truck's tyre still counts (units): its tyres are inside its boxes.</summary>
		private const float Inside = 1.5f;

		private static void Postfix(Ray shot, ref float distance, ref bool tire, ref CarTireDamage __result)
		{
			try
			{
				if (TruckBody.Live.Count == 0 || !TruckDamage.Tyre(shot, distance + Inside, out float d))
				{
					return;
				}
				// Taken by the truck's tyre: nothing of the game's beyond it.
				__result = null;
				distance = d;
				tire = true;
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("A shot at a truck's tyres failed: " + e.Message);
			}
		}
	}

	/// <summary>A shot a truck's tyre took does no damage to what the gun's ray met behind it.</summary>
	[HarmonyPatch(typeof(Gun), "HandleEnemyCollision")]
	internal static class TruckShotPatch
	{
		private static bool Prefix(Ray shotRay)
		{
			return !TruckDamage.Swallowed(shotRay);
		}
	}
}
