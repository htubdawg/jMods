using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// In a Multiplayer room the Workshop's reindeer recover this machine's wrecked driver instead of the room's wreck rule (respawn at
	/// the wreck spot after a countdown, or spectate). Both at once tow the car away and then snap it back. With the room's flow left out
	/// the other machines never see a wreck: the driver's stand-in simply follows the towed car.
	/// </summary>
	internal static class RoomWrecks
	{
		/// <summary>The room's wreck flow defers to the reindeer while a Workshop chase runs here.</summary>
		internal static bool Patched { get; private set; }

		internal static void Install(Harmony harmony)
		{
			try
			{
				// 4l3x4nd3r0/HalfGripMods mods/Multiplayer/src/RaceSync.cs at 47d3bab: WatchWreck (private static, every frame)
				// notices the local car's HP at zero, reports the wreck to the room and starts the respawn or the spectator drone.
				Type sync = AccessTools.TypeByName("Multiplayer.RaceSync");
				if (sync == null)
				{
					return;
				}
				MethodInfo watch = AccessTools.DeclaredMethod(sync, "WatchWreck", Type.EmptyTypes);
				if (watch == null)
				{
					Mod.Log.LogWarning("The Multiplayer mod no longer has RaceSync.WatchWreck: in a room its own respawn replaces the reindeer.");
					return;
				}
				MethodInfo prefix = AccessTools.DeclaredMethod(typeof(RoomWrecks), nameof(LeaveToReindeer));
				if (Harmony.GetPatchInfo(watch)?.Prefixes.Any(patch => patch.PatchMethod == prefix) != true)
				{
					harmony.Patch(watch, prefix: new HarmonyMethod(prefix));
				}
				Patched = true;
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("Could not hand room wrecks to the Workshop reindeer: " + e.Message);
			}
		}

		private static bool LeaveToReindeer() => !WorkshopRescue.HandlesLocalWreck;
	}
}
