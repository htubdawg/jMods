using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// The results (PLAN "Results"): per car, the damage it did the Yeti, the attacks aimed at it that it came through unhurt, its
	/// respawns and its time, with a medal for the time when the Yeti was beaten. Each machine keeps its own driver's row, the fight's
	/// authority (alone, or a room's host) the AI's; in a room every machine sends its rows to the others (<c>BossRoom.Msg.Result</c>).
	/// No Unity types, so <c>tools/bosssim</c> runs it.
	/// </summary>
	internal sealed class RunStats
	{
		internal sealed class Row
		{
			internal ulong Key;
			internal string Name = "";
			internal bool Human;
			internal float Damage;
			internal int Dodges, Respawns;
			/// <summary>Seconds on the race clock at the finish line; NaN while still driving.</summary>
			internal float Time = float.NaN;
			internal bool Finished => !float.IsNaN(Time);
		}

		internal enum Medal { None, Bronze, Silver, Gold }
		internal enum Outcome : byte { Incomplete, Won, Escaped }

		internal Outcome Result { get; set; }

		/// <summary>
		/// The medal times (s). The owner's run is 3 to 5 minutes of fight plus the loops' leads, the Toy Works road and the finale's
		/// exit: the offline runs finish in 330 to 395 s. Tuning waits on the owner's runs.
		/// </summary>
		internal const float GoldTime = 345f, SilverTime = 405f;

		/// <summary>AI rows' keys: this bit plus the AI's own number, so they never meet a room peer id.</summary>
		internal const ulong AiKey = 1UL << 63;

		private readonly List<Row> rows = new List<Row>(8);
		private int aiCount;

		internal IReadOnlyList<Row> Rows => rows;

		internal Row Find(ulong key)
		{
			foreach (Row row in rows)
			{
				if (row.Key == key)
				{
					return row;
				}
			}
			return null;
		}

		/// <summary>Creates a row on first use and keeps its latest assigned driver name.</summary>
		internal Row Get(ulong key, bool human, string name = null)
		{
			Row row = Find(key);
			if (row == null)
			{
				row = new Row { Key = key, Human = human, Name = !string.IsNullOrWhiteSpace(name) ? name : (human ? "Player" : "AI " + ++aiCount) };
				rows.Add(row);
			}
			else if (!string.IsNullOrWhiteSpace(name))
			{
				row.Name = name;
			}
			return row;
		}

		/// <summary>Another machine's row as it sent it: replaces what was known.</summary>
		internal void Take(Row sent)
		{
			Row row = Get(sent.Key, sent.Human, sent.Name);
			row.Damage = sent.Damage;
			row.Dodges = sent.Dodges;
			row.Respawns = sent.Respawns;
			row.Time = sent.Time;
		}

		internal bool TakeRoomRow(int race, int expectedRace, ulong sender, ulong host, ulong local, Outcome outcome, Row row)
		{
			if (race != expectedRace || sender == local || (row.Human ? row.Key != sender : sender != host || (row.Key & AiKey) == 0))
			{
				return false;
			}
			Take(row);
			if (sender == host && outcome != Outcome.Incomplete)
			{
				Result = outcome;
			}
			return true;
		}

		/// <summary>Humans first (this machine's driver at the top), then the AI, each in the order they turned up.</summary>
		internal List<Row> Ordered(ulong local)
		{
			var list = new List<Row>(rows.Count);
			foreach (Row row in rows)
			{
				if (row.Key == local)
				{
					list.Add(row);
				}
			}
			foreach (bool human in new[] { true, false })
			{
				foreach (Row row in rows)
				{
					if (row.Human == human && row.Key != local)
					{
						list.Add(row);
					}
				}
			}
			return list;
		}

		internal static Medal MedalFor(float time, bool beaten)
		{
			if (!beaten || float.IsNaN(time))
			{
				return Medal.None;
			}
			return time <= GoldTime ? Medal.Gold : time <= SilverTime ? Medal.Silver : Medal.Bronze;
		}

		/// <summary>m:ss.t, or a dash while still driving.</summary>
		internal static string Clock(float time)
		{
			if (float.IsNaN(time) || time < 0f)
			{
				return "-";
			}
			int tenths = (int)System.Math.Floor(time * 10f);
			return $"{tenths / 600}:{tenths / 10 % 60:00}.{tenths % 10}";
		}
	}
}
