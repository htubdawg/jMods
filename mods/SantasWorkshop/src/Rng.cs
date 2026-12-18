namespace HalfGripSantasWorkshop
{
	// SplitMix64 from HalfGripOpenWorld/OpenWorld/src/Rng.cs at 008ce305da0c8991e85a5bee0bd0cc6b51bfc48e.
	/// <summary>Keeps the barrel sequence repeatable from the chase seed.</summary>
	internal sealed class Rng
	{
		private ulong state;

		internal Rng(ulong seed) => state = seed;

		internal ulong Next()
		{
			unchecked
			{
				state += 0x9E3779B97F4A7C15UL;
				ulong z = state;
				z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
				z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
				return z ^ (z >> 31);
			}
		}
	}
}
