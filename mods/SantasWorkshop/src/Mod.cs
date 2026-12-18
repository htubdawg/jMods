using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using HalfGripTools;
using UnityEngine.SceneManagement;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// Santa's Workshop: a point-to-point Christmas chase against a Yeti on a tractor trailer (see <c>docs/PLAN.md</c>).
	/// The machine running the encounter reads its health scale once when the chase starts.
	/// </summary>
	public class Mod : HalfGripMod
	{
		internal static ManualLogSource Log;
		internal static ConfigEntry<bool> TestMode;
		internal static ConfigEntry<bool> Verbose;
		internal static ConfigEntry<float> HealthScale;
		internal static ConfigEntry<int> TruckSpeed;

		/// <summary>This mod's room channel (HalfGripTools' <c>ctx.Net</c>, carried by the Multiplayer mod). Unused outside a room.</summary>
		internal static ModNet Wire;

		/// <summary>A detail line for the log: only written when Debug.VerboseLog is on.</summary>
		internal static void Info(string text)
		{
			if (Verbose != null && Verbose.Value)
			{
				Log.LogInfo(text);
			}
		}

		public override void Load(ModContext ctx)
		{
			Log = ctx.Log;
			TestMode = ctx.Config.Bind("Map", "TestMode", false, "Start solo races on the Santa's Workshop test course.");
			Verbose = ctx.Config.Bind("Debug", "VerboseLog", false, "Write the detailed log to the BepInEx log. Off, only warnings and errors are logged.");
			HealthScale = ctx.Config.Bind("Yeti", "HealthScale", 1f, new ConfigDescription(
				"Multiply the shared Yeti health for the next chase. The fight already adds 60% for each car past the first, AI included. In a room the host's setting applies.",
				new AcceptableValueRange<float>(BossBrain.MinHealthScale, BossBrain.MaxHealthScale)));
			TruckSpeed = ctx.Config.Bind("Truck", "CruiseSpeed", BossBrain.DefaultDashboardSpeed,
				"The truck's straight-line combat speed on the stock speedometer scale. The truck brakes for bends. In a room the host's setting applies when the next chase starts.");

			Wire = ctx.Net;
			try
			{
				ctx.Net.OnReceive(BossRoom.Received);
			}
			catch (Exception e)
			{
				Log.LogWarning("Santa's Workshop could not listen to the room (the chase runs on each machine alone): " + e.Message);
				Wire = null;
			}

			MapEntry.Ensure();
			ctx.OnSceneLoaded(scene =>
			{
				MapEntry.Ensure();
				RoomResults.Install(ctx.Harmony);
				WorkshopRoomRules.Install(ctx.Harmony);
				Track.OnSceneLoaded(scene, ctx.Folder, ctx.Harmony);
			});
			SceneManager.sceneUnloaded += Track.OnSceneUnloaded;
			SceneManager.sceneUnloaded += ForgetRoomMessages;
			ctx.OnUnload(MapEntry.Remove);
			ctx.PatchAll();
			RoomResults.Install(ctx.Harmony);
			WorkshopRoomRules.Install(ctx.Harmony);
		}

		public override void Unload()
		{
			SceneManager.sceneUnloaded -= Track.OnSceneUnloaded;
			SceneManager.sceneUnloaded -= ForgetRoomMessages;
			Track.Unload();
			WorkshopResults.Clear();
		}

		/// <summary>A message held from the last race would carry its clock into the next.</summary>
		private static void ForgetRoomMessages(Scene scene) => BossRoom.Reset();
	}
}
