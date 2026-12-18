using System;
using System.Collections.Generic;
using System.Reflection;
using HalfGripTools;
using HarmonyLib;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	// Registration and test-mode hooks adapted from HalfGripOpenWorld/OpenWorld/src/{MapEntry,Patches}.cs
	// at 008ce305da0c8991e85a5bee0bd0cc6b51bfc48e.
	internal static class MapEntry
	{
		private const int TrackId = 29;
		internal const string WorkshopName = "SantasWorkshop";
		private static RunConfig registeredConfig;
		private static bool registrationFailed;

		internal static MapDefinition Workshop { get; private set; }
		internal static int HostTrack { get; private set; }
		internal static bool IsActive => Workshop != null && RunState.ActiveMap == Workshop;
		private static bool TestMode => Workshop != null && Mod.TestMode.Value && !Net.InRoom;

		internal static void Ensure()
		{
			RunConfig config = RunConfig.Instance;
			if (config == null || config.maps == null || registrationFailed || config == registeredConfig)
			{
				return;
			}

			try
			{
				MapDefinition stadium = config.FindMap("StadiumAsh");
				MapDefinition mountain = config.FindMap("SnowNight");
				if (stadium == null || mountain == null || config.maps.Exists(map =>
					map != null && (map.trackIndex == TrackId || map.name == WorkshopName)))
				{
					throw new InvalidOperationException("Expected StadiumAsh, SnowNight and an unused track index " + TrackId + ".");
				}

				Remove();
				HostTrack = stadium.trackIndex;
				Workshop = UnityEngine.Object.Instantiate(mountain);
				Workshop.hideFlags = HideFlags.HideAndDontSave;
				Workshop.name = WorkshopName;
				Workshop.displayName = "Santa's Workshop";
				Workshop.trackIndex = TrackId;
				Workshop.allowMirror = false;
				Workshop.allowReverse = false;
				Workshop.allowMirrorReverse = false;
				Workshop.excludeFromLast = true;
				Workshop.timeEarly = Workshop.timeMid = Workshop.timeLate = 0f;
				config.maps.Add(Workshop);
				registeredConfig = config;
				Mod.Info("Registered Santa's Workshop (track " + TrackId + ", Stadium scene).");
			}
			catch (Exception e)
			{
				Remove();
				registrationFailed = true;
				Mod.Log.LogWarning("Could not register Santa's Workshop: " + e.Message);
			}
		}

		internal static void Remove()
		{
			if (Workshop != null)
			{
				if (registeredConfig != null)
				{
					registeredConfig.maps.Remove(Workshop);
				}
				UnityEngine.Object.Destroy(Workshop);
			}
			Workshop = null;
			registeredConfig = null;
		}

		private static void SetTestCourse(RunNode node)
		{
			node.map = Workshop;
			node.variant = TrackVariant.Normal;
			node.unknownMap = false;
			node.objective = RaceObjective.None;
		}

		[HarmonyPatch(typeof(MenuManager), "TrackIndex")]
		private static class LoadStadium
		{
			private static bool Prefix(ref int __result)
			{
				if (!IsActive)
				{
					return true;
				}
				__result = HostTrack;
				return false;
			}
		}

		[HarmonyPatch(typeof(RunMap), nameof(RunMap.Generate))]
		private static class TestRunMap
		{
			private static void Postfix(RunMap __result)
			{
				if (TestMode && __result != null)
				{
					foreach (RunNode node in __result.nodes)
					{
						SetTestCourse(node);
					}
				}
			}
		}

		[HarmonyPatch(typeof(RunState), nameof(RunState.BeginRace))]
		private static class TestSelectedRace
		{
			private static void Prefix()
			{
				if (RunState.HasSelection && !RunState.Over && (TestMode ||
					(Workshop != null && RunState.Selected.map == Workshop)))
				{
					SetTestCourse(RunState.Selected);
				}
			}
		}

		// Keep unfinished scenery out of ordinary runs while leaving the entry available by name for saves and lobbies.
		[HarmonyPatch]
		private static class DrawMap
		{
			private static IEnumerable<MethodBase> TargetMethods()
			{
				yield return AccessTools.DeclaredMethod(typeof(RunConfig), nameof(RunConfig.RandomMap), Type.EmptyTypes);
				yield return AccessTools.DeclaredMethod(typeof(RunConfig), nameof(RunConfig.RandomMap), new[] { typeof(List<MapDefinition>) });
			}

			// Filter before other mods draw a map, then restore even if a draw throws.
			[HarmonyPriority(Priority.First)]
			private static void Prefix(RunConfig __instance, out List<MapDefinition> __state)
			{
				__state = null;
				if (Workshop != null && __instance.maps.Contains(Workshop))
				{
					__state = __instance.maps;
					__instance.maps = __state.FindAll(map => map != Workshop);
				}
			}

			private static void Finalizer(RunConfig __instance, List<MapDefinition> __state)
			{
				if (__state != null)
				{
					__instance.maps = __state;
				}
			}
		}

		[HarmonyPatch(typeof(RunMap), "TrackCount")]
		private static class CountRunTracks
		{
			private static void Postfix(RunConfig config, ref int __result)
			{
				if (Workshop != null && config.maps.Contains(Workshop))
				{
					__result--;
				}
			}
		}
	}
}
