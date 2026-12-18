namespace HalfGripSantasWorkshop
{
	/// <summary>Places the interior on the Workshop straight and reserves the full driver corridor.</summary>
	internal static class WorkshopStageLayout
	{
		internal const float Entrance = -48f;
		internal const float Exit = 350f;
		internal const float Partition = 24.5f;
		internal const float Roof = 16f;
		internal const float Pickup = 16f / 24f;
		internal const float GrabDuration = 27f / 24f;
		internal const float RunCycle = 20f / 24f;
		internal const float RunDuration = 3.5f;
		internal const float ActorStart = 116f;
		internal const float ActorExit = 260f;

		// Owner (2026-12-05): the Workshop Yeti never got onto the truck. The truck now pulls a lead on the pack before the hall
		// and rolls slowly through the drive-through while the Yeti grabs a present on the factory floor, runs out through his
		// loading passage and the hall's far end, and leaps onto the trailer's rear bay outside. The whole scene is keyed on the
		// truck's distance (BossBrain.WorkshopScene), so it lines up on every machine and the Yeti always lands in the bay.

		/// <summary>From the loading passage out past the hall's far end, beside the factory wall (s).</summary>
		internal const float OutRunDuration = 2.25f;
		/// <summary>The leap from the snow beside the hall into the rear bay (s).</summary>
		internal const float LeapDuration = 0.85f;
		/// <summary>Grab, run, run out and leap: the scene's length in seconds of the truck's crawl.</summary>
		internal const float SceneDuration = GrabDuration + RunDuration + OutRunDuration + LeapDuration;
		/// <summary>Where the Yeti takes off, in the hall's frame: past its far end on the factory side.</summary>
		internal const float LeapX = 34f, LeapZ = 362f;
		/// <summary>The truck's crawl through the hall while the scene plays (units/s).</summary>
		internal const float BoardSpeed = 53.5f;
		internal const float TowTruckLead = 155f;
		/// <summary>The tractor's distance past the hall's anchor when the Yeti lands, so the rear bay is just past the take-off.</summary>
		internal const float BoardAhead = 440f;

		/// <summary>The hall stands on the Toy Works road's long straight.</summary>
		internal static int Leg => CourseLayout.VillageToLake;
		internal static float Local => CourseLayout.HallLocal;
	}
}
