using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Shows the driven road in the cockpit and closes connectors until the shared chase route takes them.</summary>
	internal sealed class RouteGuidance : MonoBehaviour
	{
		private readonly GameObject[] gates = new GameObject[LoopCourse.Loops.Length];
		private readonly bool[] exitRight = new bool[LoopCourse.Loops.Length];
		private ChasePath path;
		private Material red, white;
		private GUIStyle label;
		private string instruction;
		private float angle;

		internal void Build(ChasePath route, Shader shader)
		{
			path = route;
			red = new Material(shader) { color = new Color(0.78f, 0.13f, 0.09f) };
			white = new Material(shader) { color = new Color(0.94f, 0.9f, 0.72f) };
			for (int i = 0; i < gates.Length; i++)
			{
				float local = LoopCourse.ExitGateLocal(i, TestRoute.HalfWidth);
				exitRight[i] = LoopCourse.ExitIsRight(i, local);
				var pose = ChasePath.OnLeg(LoopCourse.Connectors[i], local);
				var gate = new GameObject("Barricade: " + path.Course.Legs[LoopCourse.Connectors[i]].Name);
				gate.transform.SetParent(transform, false);
				gate.transform.SetPositionAndRotation(pose.Point, Quaternion.LookRotation(pose.Forward));
				gates[i] = gate;

				float width = 2f * TestRoute.HalfWidth + 2f;
				BoxCollider barrier = gate.AddComponent<BoxCollider>();
				barrier.center = Vector3.up * 2.5f;
				barrier.size = new Vector3(width, 5f, 1.5f);
				const int panels = 13;
				float span = width / panels;
				for (int panel = 0; panel < panels; panel++)
				{
					GameObject block = GameObject.CreatePrimitive(PrimitiveType.Cube);
					Collider decorative = block.GetComponent<Collider>();
					decorative.enabled = false;
					Destroy(decorative);
					block.transform.SetParent(gate.transform, false);
					block.transform.localPosition = new Vector3(-0.5f * width + (panel + 0.5f) * span, 2.5f, 0f);
					block.transform.localScale = new Vector3(span, 3.8f, 1.5f);
					block.GetComponent<MeshRenderer>().sharedMaterial = panel % 2 == 0 ? red : white;
				}
			}
		}

		internal void UpdateGates()
		{
			for (int i = 0; i < gates.Length; i++)
			{
				if (gates[i].activeSelf && path.Course.ExitOpen(i))
				{
					gates[i].SetActive(false);
				}
			}
		}

		internal void PointDriver(Transform car, float distance, float speed)
		{
			var road = path.Sample(distance);
			Vector3 offset = Vector3.ProjectOnPlane(car.position - road.Point, Vector3.up);
			bool offRoad = offset.sqrMagnitude > TestRoute.HalfWidth * TestRoute.HalfWidth;
			float lead = offRoad ? 28f : Mathf.Clamp(52f + speed * 0.45f, 52f, 136f);
			Vector3 ahead = path.Sample(distance + lead).Point - car.position;
			angle = Vector3.SignedAngle(Vector3.ProjectOnPlane(car.forward, Vector3.up), Vector3.ProjectOnPlane(ahead, Vector3.up), Vector3.up);
			instruction = offRoad ? "REJOIN ROUTE" : "FOLLOW ROUTE";
			if (!offRoad && path.Course.TryFork(distance, out int loop, out bool exit))
			{
				if (exit)
				{
					instruction = exitRight[loop] ? "EXIT RIGHT" : "EXIT LEFT";
				}
				else
				{
					instruction = exitRight[loop] ? "KEEP LEFT" : "KEEP RIGHT";
				}
			}
		}

		private void OnGUI()
		{
			if (Event.current.type != EventType.Repaint || instruction == null ||
				GameManager.raceOver || RaceTracker.Ended || !BossChase.ShowRouteGuidance)
			{
				return;
			}
			label ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Bold };
			float unit = Mathf.Clamp(Screen.height / 55f, 14f, 28f);
			label.fontSize = Mathf.RoundToInt(unit * 0.78f);
			var panel = new Rect(unit, Screen.height * 0.23f, unit * 9.1f, unit * 2.5f);
			Vector2 center = new Vector2(panel.x + unit * 1.28f, panel.center.y);
			Color previousColor = GUI.color;
			Matrix4x4 previousMatrix = GUI.matrix;
			GUI.color = new Color(0.05f, 0.08f, 0.11f, 0.86f);
			GUI.DrawTexture(panel, Texture2D.whiteTexture);
			GUI.color = new Color(0.69f, 0.92f, 0.97f);
			GUIUtility.RotateAroundPivot(angle, center);
			float pixel = unit * 0.18f;
			for (int row = 0; row < 4; row++)
			{
				float width = (1 + 2 * row) * pixel;
				GUI.DrawTexture(new Rect(center.x - width * 0.5f, center.y + (row - 3.5f) * pixel, width, pixel), Texture2D.whiteTexture);
			}
			GUI.DrawTexture(new Rect(center.x - 1.5f * pixel, center.y + 0.5f * pixel, 3f * pixel, 3f * pixel), Texture2D.whiteTexture);
			GUI.matrix = previousMatrix;
			GUI.color = previousColor;
			GUI.Label(new Rect(panel.x + unit * 2.34f, panel.y, unit * 6.55f, panel.height), instruction, label);
		}

		private void OnDestroy()
		{
			Destroy(red);
			Destroy(white);
		}
	}
}
