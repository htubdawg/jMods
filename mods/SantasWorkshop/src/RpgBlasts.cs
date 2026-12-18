using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// The optional RPG mod's rockets against the Yeti (PLAN "Player damage"; found by name, nothing here needs it installed).
	/// Copied knowledge: 4l3x4nd3r0/HalfGripMods mods/RPG/src/RpgProjectile.cs at 47d3bab. A rocket sphere-casts its path against
	/// physics layers and blows up with <c>Explode(at, normal, struck)</c>, which only hurts <c>EnemyController</c>s; the truck's rear
	/// is open (no collider, shots come through the gun-ray patch), so a rocket would sail through the bay. Here a rocket that crosses
	/// the trailer's rear face goes off there, and every blast near the open door hurts the Yeti by the RPG's own falloff.
	/// Owner (2026-12-05): "reduced damage if it's too much: calculate the ammo × damage compared to a shotgun". A full rack of rockets
	/// never deals more than a full load of the shotgun would (<see cref="Scale"/>); it is never raised.
	/// </summary>
	internal static class RpgBlasts
	{
		private static Type projectile;
		private static MethodInfo explode, falloff;
		private static AccessTools.FieldRef<object, bool> spent;
		private static bool installed;

		internal static void Install(Harmony harmony)
		{
			if (installed)
			{
				return;
			}
			try
			{
				projectile = AccessTools.TypeByName("HalfGripRpg.RpgProjectile");
				if (projectile == null)
				{
					return;
				}
				installed = true;
				explode = AccessTools.DeclaredMethod(projectile, "Explode", new[] { typeof(Vector3), typeof(Vector3), typeof(EnemyController) });
				falloff = AccessTools.DeclaredMethod(projectile, "Falloff", new[] { typeof(float) });
				MethodInfo update = AccessTools.DeclaredMethod(projectile, "Update", Type.EmptyTypes);
				if (explode == null || falloff == null || update == null || AccessTools.DeclaredField(projectile, "spent") == null)
				{
					Mod.Log.LogWarning("The RPG mod's rocket has changed (Explode, Falloff, Update or spent missing): its rockets don't hurt the Yeti.");
					return;
				}
				spent = AccessTools.FieldRefAccess<bool>(projectile, "spent");
				harmony.Patch(update,
					prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(RpgBlasts), nameof(BeforeFlight))),
					postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(RpgBlasts), nameof(AfterFlight))));
				harmony.Patch(explode, postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(RpgBlasts), nameof(AfterBlast))));
				Mod.Info("Santa's Workshop: the RPG mod's rockets can hurt the Yeti.");
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("Could not connect the RPG mod's rockets to the Yeti: " + e.Message);
			}
		}

		private static void BeforeFlight(Component __instance, out Vector3 __state) => __state = __instance.transform.position;

		/// <summary>The rocket's step this frame: crossing the trailer's rear face, it goes off there.</summary>
		private static void AfterFlight(Component __instance, Vector3 __state)
		{
			try
			{
				if (__instance == null || spent(__instance) || !BossChase.RocketMeetsTruck(__state, __instance.transform.position, out Vector3 point, out Vector3 normal))
				{
					return;
				}
				explode.Invoke(__instance, new object[] { point, normal, null });
			}
			catch (Exception e)
			{
				Mod.Info("Workshop RPG: rocket check failed: " + e.Message);
			}
		}

		private static void AfterBlast(Vector3 at)
		{
			try
			{
				BossChase.RocketBlast(at, distance => (float)falloff.Invoke(null, new object[] { distance }));
			}
			catch (Exception e)
			{
				Mod.Info("Workshop RPG: blast check failed: " + e.Message);
			}
		}

		private static GunUpgrade scaledFor;
		private static float scale = 1f;

		/// <summary>
		/// The rocket's damage factor: a shotgun's whole load (damage per pull × capacity × loads) over the RPG's whole rack, at most 1.
		/// Worked out once per fitted RPG card; logged so a playtest can say what it came to.
		/// </summary>
		internal static float Scale(GunUpgrade rpg)
		{
			if (rpg == null)
			{
				return 1f;
			}
			if (rpg == scaledFor)
			{
				return scale;
			}
			scaledFor = rpg;
			scale = 1f;
			try
			{
				GunUpgrade shotgun = ItemCatalog.Instance?.items.OfType<GunUpgrade>()
					.FirstOrDefault(g => g != null && g != rpg && g.gunType == GunType.SHOTGUN);
				if (shotgun != null)
				{
					float shotgunLoad = Load(shotgun), rpgLoad = Load(rpg);
					scale = rpgLoad > shotgunLoad ? shotgunLoad / rpgLoad : 1f;
					Mod.Info($"Workshop RPG: shotgun load {shotgunLoad:0} ({shotgun.damage:0} × {Mathf.Max(1, shotgun.capacity)} × {Mathf.Max(1, shotgun.magazines)}), " +
						$"RPG load {rpgLoad:0} ({rpg.damage:0} × {Mathf.Max(1, rpg.capacity)} × {Mathf.Max(1, rpg.magazines)}): rockets hurt the Yeti at {scale:0.###}.");
				}
				else
				{
					Mod.Log.LogWarning("Santa's Workshop found no shotgun card to measure the RPG against: rockets hurt the Yeti at full blast damage.");
				}
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("Santa's Workshop could not measure the RPG against the shotgun: " + e.Message);
			}
			return scale;
		}

		/// <summary>Everything a gun's card holds, fired off: damage per trigger pull (all pellets) × shots a load × loads.</summary>
		private static float Load(GunUpgrade gun) => Mathf.Max(0f, gun.damage) * Mathf.Max(1, gun.capacity) * Mathf.Max(1, gun.magazines);
	}
}
