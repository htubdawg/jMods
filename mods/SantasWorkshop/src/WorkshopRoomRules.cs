using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace HalfGripSantasWorkshop
{
	/// <summary>Set the Workshop field before Multiplayer deals grid slots and sends its normal start packet.</summary>
	internal static class WorkshopRoomRules
	{
		// Race-scoped settings follow HalfGripOpenWorld/OpenWorld/src/MultiplayerLink.cs at
		// 008ce305da0c8991e85a5bee0bd0cc6b51bfc48e. The host deals the grid in HalfGripMods/mods/Multiplayer/src/
		// {Room,Settings,Bots,RaceSync}.cs at 47d3babfc4fc1f1da1fcc9283099f8b1e2800ba5.
		private static bool tried;
		private static FieldInfo race, map, ai, aggression, kit, stage, spread, noGun;
		private static MethodInfo saveLobby;
		private static readonly MethodInfo applyRules = typeof(WorkshopRoomRules).GetMethod(nameof(Apply), BindingFlags.Static | BindingFlags.NonPublic);
		private static int likeARun;

		internal static void Install(Harmony harmony)
		{
			Type room = AccessTools.TypeByName("Multiplayer.Room");
			if (tried || room == null) return;
			tried = true;
			try
			{
				Type settings = AccessTools.TypeByName("Multiplayer.RaceSettings");
				Type bots = AccessTools.TypeByName("Multiplayer.Bots");
				race = Field(room, "Race");
				map = Field(settings, "Map");
				ai = Field(settings, "Ai");
				aggression = Field(settings, "Aggression");
				kit = Field(settings, "Kit");
				stage = Field(settings, "Stage");
				spread = Field(settings, "Spread");
				likeARun = (int)Field(bots, "KitLikeARun").GetRawConstantValue();
				MethodInfo roll = AccessTools.DeclaredMethod(bots, "Roll", new[] { settings, typeof(int) });
				noGun = Field(roll.ReturnType, "NoGun");
				saveLobby = AccessTools.DeclaredMethod(AccessTools.TypeByName("Multiplayer.Pvp"), "Save", new[] { settings });
				MethodInfo start = AccessTools.DeclaredMethod(room, "StartRace", Type.EmptyTypes);
				MethodInfo capacity = AccessTools.DeclaredPropertyGetter(settings, "Cap");
				MethodInfo proxy = AccessTools.DeclaredMethod(AccessTools.TypeByName("Multiplayer.RaceSync"), "SpawnProxy");
				if (saveLobby == null || start == null || capacity == null || proxy == null)
				{
					throw new MissingMethodException("Expected Multiplayer's lobby save, race start, capacity and proxy spawn.");
				}
				harmony.Patch(start, transpiler: Hook(nameof(ApplyAfterSave)));
				harmony.Patch(capacity, postfix: Hook(nameof(WorkshopCapacity)));
				harmony.Patch(roll, postfix: Hook(nameof(ArmBot)));
				harmony.Patch(proxy, prefix: Hook(nameof(ArmProxy)), finalizer: Hook(nameof(RestorePrefabGun)));
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("Workshop could not bind Multiplayer's grid and bot settings: " + e.Message);
			}
		}

		private static FieldInfo Field(Type type, string name) => AccessTools.DeclaredField(type, name)
			?? throw new MissingFieldException(type?.FullName, name);

		private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(WorkshopRoomRules), name);

		private static bool IsWorkshop(object settings) => settings != null && (string)map.GetValue(settings) == MapEntry.WorkshopName;

		private static IEnumerable<CodeInstruction> ApplyAfterSave(IEnumerable<CodeInstruction> original)
		{
			// At this point Random has resolved to a real map and the host has saved the lobby defaults.
			var code = original.ToList();
			int index = code.FindIndex(instruction => instruction.Calls(saveLobby));
			if (index < 0 || code.Count(instruction => instruction.Calls(saveLobby)) != 1)
			{
				throw new InvalidOperationException("Could not find the lobby-save call before grid allocation.");
			}
			// Keep the original instruction's branch labels on Dup.
			code[index].opcode = OpCodes.Dup;
			code[index].operand = null;
			code.Insert(index + 1, new CodeInstruction(OpCodes.Call, saveLobby));
			code.Insert(index + 2, new CodeInstruction(OpCodes.Call, applyRules));
			return code;
		}

		private static void Apply(object settings)
		{
			if (!IsWorkshop(settings)) return;
			// Multiplayer caps the requested bots at the number of seats left after seating the humans.
			ai.SetValue(settings, TestRoute.GridSize);
			aggression.SetValue(settings, 2); // HARDCORE
			kit.SetValue(settings, likeARun);
			stage.SetValue(settings, 2); // LATE
			spread.SetValue(settings, 0); // SAME settings for every slot, with each bot's own upgrade rolls
		}

		private static void WorkshopCapacity(object __instance, ref int __result)
		{
			if (IsWorkshop(__instance)) __result = TestRoute.GridSize;
		}

		private static void ArmBot(object __0, object __result)
		{
			if (IsWorkshop(__0) && __result != null)
			{
				// SpawnAi uses this chance during EnemyGun.Awake and restores the prefab immediately after.
				noGun.SetValue(__result, 0f);
			}
		}

		private static void ArmProxy(TrackManager manager, bool ai, out (EnemyGun Gun, float Chance) __state)
		{
			__state = default;
			if (!ai || !IsWorkshop(race.GetValue(null)) || manager.enemyCarPrefab == null) return;
			EnemyGun gun = manager.enemyCarPrefab.GetComponentInChildren<EnemyGun>(true);
			if (gun == null) return;
			__state = (gun, gun.noGunChance);
			gun.noGunChance = 0f;
		}

		private static void RestorePrefabGun((EnemyGun Gun, float Chance) __state)
		{
			if (__state.Gun != null) __state.Gun.noGunChance = __state.Chance;
		}
	}
}
