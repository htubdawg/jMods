using System;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Keeps Workshop results alive across the switch from the track to the game's existing results UI.</summary>
	internal static class WorkshopResults
	{
		private static RunStats solo, presentingSolo, room;
		private static int roomRace;
		private static ulong roomLocal, roomHost;
		private static bool widenSoloCard;

		internal static int? BeginRoom(RunStats stats, ulong local)
		{
			solo = null;
			room = null;
			if (!RoomResults.TryRace(out roomRace, out roomHost))
			{
				return null;
			}
			room = stats;
			roomLocal = local;
			return roomRace;
		}

		internal static RunStats CurrentRoom => room != null && RoomResults.TryRace(out int race, out ulong host) &&
			race == roomRace && host == roomHost ? room : null;

		// A spectator can open the room's table without having a Workshop car of their own.
		internal static RunStats RoomForDisplay()
		{
			if (CurrentRoom == null && RoomResults.TryRace(out int race, out ulong host))
			{
				room = new RunStats();
				roomRace = race;
				roomHost = host;
				roomLocal = HalfGripTools.Net.LocalId;
			}
			return CurrentRoom;
		}

		internal static bool ReadRoomRows()
		{
			var messages = BossRoom.TakeResults();
			if (messages == null || CurrentRoom == null)
			{
				return false;
			}
			bool changed = false;
			foreach (var (sender, data) in messages)
			{
				if (BossRoom.ReadResult(data, out int race, out var outcome, out var row))
				{
					changed |= room.TakeRoomRow(race, roomRace, sender, roomHost, roomLocal, outcome, row);
				}
			}
			return changed;
		}

		internal static void Clear()
		{
			solo = presentingSolo = room = null;
			widenSoloCard = false;
			BossRoom.TakeResults();
		}

		internal static string Heading(RunStats.Outcome outcome) => outcome switch
		{
			RunStats.Outcome.Won => "YETI BEATEN",
			RunStats.Outcome.Escaped => "YETI ESCAPED",
			_ => "CHASE INCOMPLETE",
		};

		internal static string SafeName(string name)
		{
			return (name ?? "").Replace('<', '(').Replace('>', ')').Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
		}

		internal static string MedalText(RunStats.Medal medal) => medal switch
		{
			RunStats.Medal.Gold => "<color=#FFD700>GOLD</color>",
			RunStats.Medal.Silver => "<color=#D8E2EA>SILVER</color>",
			RunStats.Medal.Bronze => "<color=#D08A4A>BRONZE</color>",
			_ => "—",
		};

		private static string SoloTable(RunStats stats)
		{
			const string Columns = "<pos=9em>{0}<pos=13.7em>{1}<pos=18.4em>{2}<pos=24.3em>{3}<pos=28.1em>{4}";
			var table = new StringBuilder("<align=left><color=#B9B9B9>DRIVER");
			table.AppendFormat(Columns, "DAMAGE", "DODGES", "RESPAWNS", "TIME", "MEDAL").Append("</color>");
			foreach (RunStats.Row row in stats.Ordered(0UL))
			{
				table.Append('\n').Append(SafeName(row.Name)).AppendFormat(Columns, $"{row.Damage:0.0}",
					row.Human ? row.Dodges.ToString() : "—", row.Respawns, row.Finished ? RunStats.Clock(row.Time) : "DNF",
					MedalText(RunStats.MedalFor(row.Time, stats.Result == RunStats.Outcome.Won)));
			}
			return table.Append("</align>").ToString();
		}

		[HarmonyPatch(typeof(RaceSummary), nameof(RaceSummary.Record))]
		private static class RecordSolo
		{
			private static void Postfix() => solo = BossChase.CaptureSoloResults();
		}

		// In 0.419 both branches of ItemUnlockPopup consume RaceSummary before creating their stock TooltipBoxes.
		[HarmonyPatch(typeof(ItemUnlockPopup), "TryTakeRaceCard")]
		private static class SoloRaceCard
		{
			private static void Prefix() => presentingSolo = RaceSummary.Pending ? solo : null;

			private static void Finalizer(bool __result)
			{
				if (presentingSolo != null)
				{
					widenSoloCard = __result;
					solo = null;
				}
				presentingSolo = null;
			}
		}

		[HarmonyPatch(typeof(ItemUnlockPopup), "TryTakeRunCard")]
		private static class SoloRunCard
		{
			private static void Prefix() => presentingSolo = RunState.Over && RaceSummary.Pending ? solo : null;

			private static void Finalizer(bool __result)
			{
				if (__result && presentingSolo != null)
				{
					widenSoloCard = true;
					solo = null;
				}
				presentingSolo = null;
			}
		}

		[HarmonyPatch(typeof(ItemUnlockPopup), "Present")]
		private static class SoloCardWidth
		{
			private static void Prefix(ItemUnlockPopup __instance, out TooltipSkin __state)
			{
				__state = null;
				if (!widenSoloCard) return;
				widenSoloCard = false;
				Canvas root = __instance.GetComponentInParent<Canvas>()?.rootCanvas;
				if (root == null || !(root.transform is RectTransform rect)) return;
				__state = __instance.skin;
				TooltipSkin tableSkin = __state.Recoloured(__state.tint);
				tableSkin.maxWidth = rect.rect.width * 0.90f;
				tableSkin.fontSize = Mathf.Min(tableSkin.fontSize, tableSkin.maxWidth / 34f);
				__instance.skin = tableSkin;
			}

			private static void Finalizer(ItemUnlockPopup __instance, TooltipSkin __state)
			{
				if (__state != null) __instance.skin = __state;
			}
		}

		[HarmonyPatch(typeof(RaceSummary), nameof(RaceSummary.Header))]
		private static class SoloHeading
		{
			private static void Postfix(ref string __result)
			{
				if (presentingSolo != null)
				{
					bool won = presentingSolo.Result == RunStats.Outcome.Won;
					__result = $"<size=120%><b><color=#{RaceOutcomeText.Hex(won)}>{Heading(presentingSolo.Result)}</color></b></size>";
				}
			}
		}

		[HarmonyPatch(typeof(RaceSummary), nameof(RaceSummary.Tint))]
		private static class SoloTint
		{
			private static void Postfix(ref Color __result)
			{
				if (presentingSolo != null) __result = RaceOutcomeText.Colour(presentingSolo.Result == RunStats.Outcome.Won);
			}
		}

		[HarmonyPatch(typeof(RaceSummary), nameof(RaceSummary.Stats))]
		private static class SoloStats
		{
			private static void Postfix(ref string __result)
			{
				if (presentingSolo != null) __result = SoloTable(presentingSolo);
			}
		}

		[HarmonyPatch(typeof(RaceSummary), nameof(RaceSummary.RunStats))]
		private static class SoloFinalRunStats
		{
			private static void Postfix(ref string __result)
			{
				if (presentingSolo != null)
				{
					__result += "\n\n<b>" + Heading(presentingSolo.Result) + "</b>\n" + SoloTable(presentingSolo);
				}
			}
		}
	}
}
