using System;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Uses the equipped gun's stock rack so a partial refill still spawns the correct clips or shells.</summary>
	internal static class BarrelAmmo
	{
		private const int Magazines = 2;
		private static readonly Func<MagazineManager, int, int> SpawnEntities =
			(Func<MagazineManager, int, int>)typeof(MagazineManager)
				.GetMethod("SpawnEntities", BindingFlags.Instance | BindingFlags.NonPublic)
				.CreateDelegate(typeof(Func<MagazineManager, int, int>));

		internal static int Refill(CarLink player, Gun gun, out bool full)
		{
			int amount = FindRack(player, gun, out MagazineManager rack, out full);
			return amount > 0 ? SpawnEntities(rack, amount) : 0;
		}

		internal static bool CanRefill(CarLink player) => FindRack(player, null, out _, out _) > 0;

		private static int FindRack(CarLink player, Gun gun, out MagazineManager rack, out bool full)
		{
			rack = null;
			full = false;
			if (gun == null)
			{
				foreach (Gun equipped in Object.FindObjectsByType<Gun>(FindObjectsSortMode.None))
				{
					if (equipped.isActiveAndEnabled && equipped.carLink == player && equipped.RequiredGunType == PlayerStats.gun)
					{
						gun = equipped;
						break;
					}
				}
			}

			if (gun == null || gun.carLink != player || Stats.Get(Stat.HpPerShot, 0f) < 0f)
			{
				return 0;
			}

			rack = gun is NPumpActionGun pump && pump.shellHolder != null
				? pump.shellHolder.GetComponent<MagazineManager>()
				: gun.GetComponentInChildren<MagazineManager>();
			if (rack == null || !rack.isActiveAndEnabled)
			{
				Mod.Info("Ammo barrel hit: the equipped gun has no active ammo rack.");
				return 0;
			}

			int room = rack.Room;
			full = room == 0;
			int requested = Mathf.RoundToInt(Stats.Get(Stat.AmmoPickup, Magazines));
			int amount = BarrelRules.AmmoThatFits(requested, rack.entitiesPerMagazine, room);
			// Grant(2) goes through SpawnEntities, which rejects the whole amount when it exceeds Room.
			// Offer only what fits, including a single loose shell in a pump shotgun's rack.
			return amount;
		}
	}
}
