using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// Whom the Yeti aims each attack at (owner's decision, PLAN "Threat"): about half the time the human who did him the most damage in
	/// the last 20 s, otherwise spread over the others, and never the same driver twice in a row while someone else is in reach. Only the
	/// fight's authority (alone, or a room's host) picks; the pick goes out in the attack cue, so nothing here has to match across machines.
	/// Drivers are named by their room peer id (the sender of a hit claim, the Multiplayer mod's <c>RemoteCar.PeerId</c>); alone, 0.
	/// AI teammates' hits don't count: the Yeti only aims at humans. No Unity types, so <c>tools/bosssim</c> runs it.
	/// </summary>
	internal sealed class Threat
	{
		/// <summary>How far back the Yeti remembers who hurt him.</summary>
		internal const float Memory = 20f;

		/// <summary>The share of attacks aimed at the top damage dealer.</summary>
		internal const double TopShare = 0.5;

		private readonly List<(ulong Who, float Time, float Damage)> hits = new List<(ulong, float, float)>();
		private readonly List<int> spread = new List<int>(8);
		private readonly Rng rng;

		/// <summary>Who the last attack was aimed at; <see cref="HasLast"/> false before the first.</summary>
		internal ulong Last { get; private set; }
		internal bool HasLast { get; private set; }

		internal Threat(ulong seed) => rng = new Rng(seed ^ 0x7468726561745FUL);

		/// <summary>A hit the fight accepted, from human <paramref name="who"/> at fight time <paramref name="time"/>.</summary>
		internal void Record(ulong who, float time, float damage)
		{
			if (damage > 0f)
			{
				hits.Add((who, time, damage));
			}
		}

		/// <summary>The damage <paramref name="who"/> did in the last <see cref="Memory"/> seconds.</summary>
		internal float Recent(ulong who, float now)
		{
			float sum = 0f;
			foreach (var hit in hits)
			{
				if (hit.Who == who && now - hit.Time <= Memory)
				{
					sum += hit.Damage;
				}
			}
			return sum;
		}

		/// <summary>
		/// The index in <paramref name="candidates"/> (the humans in reach, in a fixed order) to aim at, or -1 with none. Ties go to the
		/// lower index.
		/// </summary>
		internal int Pick(IReadOnlyList<ulong> candidates, float now)
		{
			hits.RemoveAll(h => now - h.Time > Memory);
			int count = candidates.Count;
			if (count == 0)
			{
				return -1;
			}
			// One draw per attack whatever the field, so the sequence doesn't shift as drivers come into reach.
			double roll = (rng.Next() >> 11) * (1.0 / 9007199254740992.0);
			ulong spreadDraw = rng.Next();
			int pick = 0;
			if (count > 1)
			{
				int top = -1;
				float topDamage = 0f;
				for (int i = 0; i < count; i++)
				{
					float damage = Recent(candidates[i], now);
					if (damage > topDamage)
					{
						top = i;
						topDamage = damage;
					}
				}
				if (roll < TopShare && top >= 0 && !(HasLast && candidates[top] == Last))
				{
					pick = top;
				}
				else
				{
					spread.Clear();
					for (int i = 0; i < count; i++)
					{
						if (!(HasLast && candidates[i] == Last))
						{
							spread.Add(i);
						}
					}
					pick = spread.Count == 0 ? 0 : spread[(int)(spreadDraw % (ulong)spread.Count)];
				}
			}
			Last = candidates[pick];
			HasLast = true;
			return pick;
		}
	}
}
