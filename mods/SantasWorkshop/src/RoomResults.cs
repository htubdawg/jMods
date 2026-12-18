using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HalfGripTools;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Adapts the Multiplayer results table in place and leaves its navigation and room flow intact.</summary>
	internal static class RoomResults
	{
		// Verified against HalfGripMods/mods/Multiplayer/src/{LobbyScreen,Room,RaceSync}.cs
		// at 47d3babfc4fc1f1da1fcc9283099f8b1e2800ba5. Multiplayer's classes are internal.
		private static FieldInfo roomActive, raceSettings, raceMap, seed, hostId, phase, nativeResults, lineId, lineAi, lineName, lineState, lineTime;
		private static MethodInfo refresh, ensureRows;
		private static bool installed, warned;

		internal static void Install(Harmony harmony)
		{
			if (installed || warned) return;
			Type room = AccessTools.TypeByName("Multiplayer.Room");
			Type lobby = AccessTools.TypeByName("Multiplayer.LobbyScreen");
			if (room == null || lobby == null) return;
			try
			{
				roomActive = RequiredField(room, "Active");
				raceSettings = RequiredField(room, "Race");
				raceMap = RequiredField(raceSettings.FieldType, "Map");
				seed = RequiredField(room, "Seed");
				hostId = RequiredField(room, "HostId");
				phase = RequiredField(room, "Phase");
				nativeResults = RequiredField(room, "Results");
				Type line = nativeResults.FieldType.GetGenericArguments()[0];
				lineId = RequiredField(line, "Id");
				lineAi = RequiredField(line, "Ai");
				lineName = RequiredField(line, "Name");
				lineState = RequiredField(line, "State");
				lineTime = RequiredField(line, "Time");
				foreach (string field in new[] { "resultsView", "resultsInfo", "resultContent", "resultCells", "resultRows", "builtResults", "totalTitle" })
				{
					RequiredField(lobby, field);
				}
				refresh = RequiredMethod(lobby, "RefreshResults");
				ensureRows = RequiredMethod(lobby, "EnsureResultRows");
				MethodInfo publish = RequiredMethod(room, "PublishResults");
				MethodInfo enter = RequiredMethod(room, "LocalEnterResults");
				MethodInfo show = RequiredMethod(room, "ShowResults");
				MethodInfo finish = RequiredMethod(AccessTools.TypeByName("Multiplayer.RaceSync"), "OnCrossedLine");

				harmony.Patch(refresh, prefix: new HarmonyMethod(typeof(RoomResults), nameof(RestoreStock)),
					postfix: new HarmonyMethod(typeof(RoomResults), nameof(FillWorkshop)));
				harmony.Patch(publish, prefix: new HarmonyMethod(typeof(RoomResults), nameof(BeforePublish)));
				foreach (MethodInfo method in new[] { enter, show, finish })
				{
					harmony.Patch(method, prefix: new HarmonyMethod(typeof(BossChase), nameof(BossChase.FlushRoomResults)));
				}
				installed = true;
			}
			catch (Exception e)
			{
				warned = true;
				Mod.Log.LogWarning("Workshop could not bind Multiplayer's results screen: " + e.Message);
			}
		}

		private static FieldInfo RequiredField(Type type, string name) =>
			AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

		private static MethodInfo RequiredMethod(Type type, string name) =>
			AccessTools.Method(type, name) ?? throw new MissingMethodException(type?.FullName, name);

		internal static bool TryRace(out int race, out ulong host)
		{
			race = 0;
			host = 0UL;
			if (!installed || !(bool)roomActive.GetValue(null)) return false;
			object settings = raceSettings.GetValue(null);
			if (settings == null || (string)raceMap.GetValue(settings) != MapEntry.WorkshopName) return false;
			race = (int)seed.GetValue(null);
			host = (ulong)hostId.GetValue(null);
			return true;
		}

		private static void BeforePublish(bool __0)
		{
			if (__0) BossChase.FlushRoomResults();
		}

		private static void RestoreStock(RectTransform ___resultsView)
		{
			if (WorkshopResults.CurrentRoom == null)
			{
				___resultsView.GetComponent<ResultsTable>()?.Restore();
			}
		}

		private static void FillWorkshop(MonoBehaviour __instance, RectTransform ___resultsView, TMP_Text ___resultsInfo,
			RectTransform ___resultContent, TMP_Text[][] ___resultCells, GameObject[] ___resultRows, ref int ___builtResults, TMP_Text ___totalTitle)
		{
			RunStats stats = WorkshopResults.RoomForDisplay();
			if (stats == null) return;

			var table = ___resultsView.GetComponent<ResultsTable>();
			try
			{
				WorkshopResults.ReadRoomRows();
				if (table == null)
				{
					table = ___resultsView.gameObject.AddComponent<ResultsTable>();
					table.Bind(__instance, ___resultsView, ___resultCells);
				}
				if (!table.Ready) return;

				var stockHumans = new Dictionary<ulong, (string Name, int State, float Time, string Total)>();
				var stockAllies = new Dictionary<string, (int State, float Time)>(StringComparer.Ordinal);
				int index = 0;
				foreach (object line in (IEnumerable)nativeResults.GetValue(null))
				{
					if (index >= ___resultCells.Length) break;
					if ((bool)lineAi.GetValue(line))
					{
						string name = (string)lineName.GetValue(line);
						if (!string.IsNullOrWhiteSpace(name))
						{
							stockAllies[name] = ((int)lineState.GetValue(line), (float)lineTime.GetValue(line));
						}
					}
					else
					{
						stockHumans[(ulong)lineId.GetValue(line)] = ((string)lineName.GetValue(line), (int)lineState.GetValue(line),
							(float)lineTime.GetValue(line), ___resultCells[index]?[7].text ?? "");
					}
					index++;
				}

				bool over = phase.GetValue(null)?.ToString() == "Results";
				var humans = new List<(RunStats.Row Stats, string Name, float Finish, string Time, string Total)>();
				var allies = new List<(RunStats.Row Stats, string Name, float Finish, string Time, string Total)>();
				foreach (RunStats.Row row in stats.Ordered(Net.LocalId))
				{
					if (!row.Human)
					{
						stockAllies.Remove(row.Name, out var stockAlly);
						float allyFinish = row.Finished ? row.Time : StockFinish(stockAlly.State, stockAlly.Time);
						allies.Add((row, row.Name, allyFinish, TimeLabel(allyFinish, stockAlly.State, over), ""));
						continue;
					}
					stockHumans.Remove(row.Key, out var stock);
					float finish = row.Finished ? row.Time : StockFinish(stock.State, stock.Time);
					humans.Add((row, stock.Name ?? row.Name, finish, TimeLabel(finish, stock.State, over), stock.Total));
				}
				foreach (var stock in stockHumans.Values)
				{
					float finish = StockFinish(stock.State, stock.Time);
					humans.Add((null, stock.Name, finish, TimeLabel(finish, stock.State, over), stock.Total));
				}
				foreach (var stock in stockAllies)
				{
					float finish = StockFinish(stock.Value.State, stock.Value.Time);
					allies.Add((null, stock.Key, finish, TimeLabel(finish, stock.Value.State, over), ""));
				}
				var rows = humans;
				rows.AddRange(allies);
				int count = Math.Min(rows.Count, ___resultRows.Length);
				if (count > ___builtResults)
				{
					ensureRows.Invoke(__instance, new object[] { count });
				}

				table.Apply();
				string outcome = !over && stats.Result == RunStats.Outcome.Incomplete ? "" : WorkshopResults.Heading(stats.Result);
				___resultsInfo.text = string.IsNullOrEmpty(___resultsInfo.text) ? outcome :
					string.IsNullOrEmpty(outcome) ? ___resultsInfo.text : outcome + "  ·  " + ___resultsInfo.text;
				bool tournament = ___totalTitle.gameObject.activeSelf;
				___resultContent.sizeDelta = new Vector2(___resultContent.sizeDelta.x, Mathf.Max(494f, count * 66f));
				for (int i = 0; i < ___builtResults; i++)
				{
					___resultRows[i].SetActive(i < count);
					if (i >= count) continue;
					var (row, name, finish, time, total) = rows[i];
					TMP_Text[] cells = ___resultCells[i];
					cells[0].text = "";
					cells[1].text = WorkshopResults.SafeName(name);
					cells[1].textWrappingMode = TextWrappingModes.NoWrap;
					cells[1].overflowMode = TextOverflowModes.Ellipsis;
					cells[2].text = row == null ? "—" : $"{row.Damage:0.0}";
					cells[3].text = time;
					cells[4].text = row != null && row.Human ? row.Dodges.ToString() : "—";
					cells[5].text = row != null ? row.Respawns.ToString() : "—";
					cells[6].text = WorkshopResults.MedalText(RunStats.MedalFor(finish, stats.Result == RunStats.Outcome.Won));
					cells[7].text = tournament ? total ?? "" : "";
					___resultRows[i].GetComponent<RectTransform>().sizeDelta = new Vector2(tournament ? 1800f : 1500f, 58f);
					Color ink = i >= rows.Count - allies.Count ? Color.white : new Color(1f, 0.55f, 0f, 1f);
					foreach (TMP_Text cell in cells) cell.color = ink;
				}
			}
			catch (Exception e)
			{
				if (table != null) table.Fail(e);
				else if (!warned)
				{
					warned = true;
					Mod.Log.LogWarning("Workshop could not populate Multiplayer's results screen: " + e.Message);
				}
			}
		}

		private static float StockFinish(int stockState, float stockTime) => stockState == 0 && stockTime > 0f ? stockTime : float.NaN;

		private static string TimeLabel(float finish, int stockState, bool over) =>
			!float.IsNaN(finish) ? RunStats.Clock(finish) :
			stockState == 2 ? "WRECKED" : over ? "DNF" : "RACING";

		private sealed class ResultsTable : MonoBehaviour
		{
			private static readonly string[] Stock = { "PLAYER", "BEST LAP", "TOTAL TIME", "KOS", "WOS", "SCORE" };
			private static readonly string[] Headers = { "DRIVER", "DAMAGE", "TIME", "<size=76%>DODGES</size>", "<size=70%>RESPAWNS</size>", "MEDAL" };
			private readonly TMP_Text[] titles = new TMP_Text[Stock.Length];
			private MonoBehaviour lobby;
			private TMP_Text[][] cells;
			private TMP_Text heading;
			private bool applied;
			internal bool Ready { get; private set; }

			internal void Bind(MonoBehaviour owner, RectTransform view, TMP_Text[][] source)
			{
				lobby = owner;
				cells = source;
				heading = view.Find("Header")?.GetComponent<TMP_Text>();
				foreach (Transform child in view)
				{
					TMP_Text label = child.GetComponent<TMP_Text>();
					int index = label == null ? -1 : Array.IndexOf(Stock, label.text);
					if (index >= 0) titles[index] = label;
				}
				Ready = heading != null && Array.TrueForAll(titles, label => label != null);
				if (!Ready) throw new InvalidOperationException("The native results headings were not found.");
			}

			internal void Apply()
			{
				if (applied) return;
				applied = true;
				heading.text = "WORKSHOP RESULTS";
				for (int i = 0; i < titles.Length; i++) titles[i].text = Headers[i];
			}

			internal void Restore()
			{
				if (!applied) return;
				applied = false;
				heading.text = "RACE RESULTS";
				for (int i = 0; i < titles.Length; i++) titles[i].text = Stock[i];
				foreach (TMP_Text[] row in cells)
				{
					if (row == null) continue;
					row[1].textWrappingMode = TextWrappingModes.Normal;
					row[1].overflowMode = TextOverflowModes.Overflow;
				}
			}

			internal void Fail(Exception e)
			{
				Restore();
				Ready = false;
				Mod.Log.LogWarning("Workshop could not populate Multiplayer's results screen: " + e.Message);
			}

			private void Update()
			{
				if (Ready && WorkshopResults.CurrentRoom != null && WorkshopResults.ReadRoomRows())
				{
					try
					{
						refresh.Invoke(lobby, null);
					}
					catch (Exception e)
					{
						Fail(e);
					}
				}
			}
		}
	}
}
