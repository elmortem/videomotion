using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VideoMotion
{
	public sealed class MotionFloorView : IDisposable
	{
		private const float Radius = 8;
		private const float Spacing = 0.5f;
		private const int Pieces = 64;
		public readonly GameObject Root;
		private readonly GameObject floor;
		private readonly Mesh grid;
		private readonly Material material;
		private readonly GameObject[] cameras = new GameObject[2];
		private readonly Mesh[] frustums = new Mesh[2];
		private readonly Vector2[] shapes = new Vector2[2];
		private readonly Color[] colors = { new Color(0.23f, 0.65f, 0.95f), new Color(1, 0.62f, 0.25f) };

		public MotionFloorView(Color background)
		{
			material = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
			material.SetInt("_SrcBlend", (int)BlendMode.One);
			material.SetInt("_DstBlend", (int)BlendMode.Zero);
			material.SetInt("_ZWrite", 1);
			material.SetInt("_ZTest", (int)CompareFunction.LessEqual);
			material.SetInt("_Cull", (int)CullMode.Off);
			material.renderQueue = (int)RenderQueue.Geometry;
			Root = new GameObject("Floor and cameras") { hideFlags = HideFlags.HideAndDontSave };
			grid = Grid(background);
			floor = Part("Floor", grid, 2);
			for (int i = 0; i < cameras.Length; i++)
			{
				frustums[i] = new Mesh { name = "Camera " + i, hideFlags = HideFlags.HideAndDontSave };
				cameras[i] = Part("Camera " + i, frustums[i], 1);
			}
		}

		public void SetFloor(bool visible, Quaternion rotation, Vector3 position, Vector3 focus)
		{
			floor.SetActive(visible);
			if (!visible)
			{
				return;
			}
			Vector3 local = Quaternion.Inverse(rotation) * (focus - position);
			floor.transform.SetPositionAndRotation(position + rotation * new Vector3(Mathf.Round(local.x), 0, Mathf.Round(local.z)), rotation);
		}

		public void SetCamera(int index, bool visible, Vector3 position, Quaternion rotation, float fov, float aspect)
		{
			cameras[index].SetActive(visible);
			if (!visible)
			{
				return;
			}
			var shape = new Vector2(fov, aspect);
			if (shapes[index] != shape)
			{
				shapes[index] = shape;
				Frustum(frustums[index], fov, aspect, colors[index]);
			}
			cameras[index].transform.SetPositionAndRotation(position, rotation);
		}

		public void Dispose()
		{
			UnityEngine.Object.DestroyImmediate(Root);
			UnityEngine.Object.DestroyImmediate(grid);
			foreach (Mesh mesh in frustums)
			{
				UnityEngine.Object.DestroyImmediate(mesh);
			}
			UnityEngine.Object.DestroyImmediate(material);
		}

		private GameObject Part(string name, Mesh mesh, int submeshes)
		{
			var part = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
			part.transform.SetParent(Root.transform, false);
			part.AddComponent<MeshFilter>().sharedMesh = mesh;
			var renderer = part.AddComponent<MeshRenderer>();
			var materials = new Material[submeshes];
			for (int i = 0; i < submeshes; i++)
			{
				materials[i] = material;
			}
			renderer.sharedMaterials = materials;
			renderer.shadowCastingMode = ShadowCastingMode.Off;
			renderer.receiveShadows = false;
			return part;
		}

		private static Mesh Grid(Color background)
		{
			var vertices = new List<Vector3>();
			var tints = new List<Color>();
			var fill = new List<int>();
			var lines = new List<int>();
			var surface = new Color(0.09f, 0.104f, 0.128f);
			var minor = new Color(0.19f, 0.215f, 0.25f);
			var major = new Color(0.32f, 0.35f, 0.4f);
			const int rings = 16;
			const int segments = 72;
			vertices.Add(new Vector3(0, -0.004f, 0));
			tints.Add(surface);
			for (int ring = 1; ring <= rings; ring++)
			{
				float radius = Radius * ring / rings;
				for (int segment = 0; segment < segments; segment++)
				{
					float angle = segment * Mathf.PI * 2 / segments;
					vertices.Add(new Vector3(Mathf.Cos(angle) * radius, -0.004f, Mathf.Sin(angle) * radius));
					tints.Add(Fade(surface, background, radius));
				}
			}
			for (int segment = 0; segment < segments; segment++)
			{
				fill.Add(0);
				fill.Add(1 + (segment + 1) % segments);
				fill.Add(1 + segment);
			}
			for (int ring = 1; ring < rings; ring++)
			{
				int inner = 1 + (ring - 1) * segments;
				int outer = inner + segments;
				for (int segment = 0; segment < segments; segment++)
				{
					int next = (segment + 1) % segments;
					fill.Add(inner + segment);
					fill.Add(inner + next);
					fill.Add(outer + segment);
					fill.Add(inner + next);
					fill.Add(outer + next);
					fill.Add(outer + segment);
				}
			}
			int steps = Mathf.RoundToInt(Radius / Spacing);
			for (int i = -steps; i <= steps; i++)
			{
				float offset = i * Spacing;
				Color color = i % 2 == 0 ? major : minor;
				Line(vertices, tints, lines, new Vector3(-Radius, 0, offset), new Vector3(Radius, 0, offset), color, background);
				Line(vertices, tints, lines, new Vector3(offset, 0, -Radius), new Vector3(offset, 0, Radius), color, background);
			}
			var mesh = new Mesh { name = "Motion floor", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
			mesh.SetVertices(vertices);
			mesh.SetColors(tints);
			mesh.subMeshCount = 2;
			mesh.SetIndices(fill, MeshTopology.Triangles, 0);
			mesh.SetIndices(lines, MeshTopology.Lines, 1);
			mesh.RecalculateBounds();
			return mesh;
		}

		private static void Line(List<Vector3> vertices, List<Color> tints, List<int> lines, Vector3 from, Vector3 to, Color color, Color background)
		{
			int start = vertices.Count;
			for (int piece = 0; piece <= Pieces; piece++)
			{
				Vector3 point = Vector3.Lerp(from, to, (float)piece / Pieces);
				vertices.Add(point);
				tints.Add(Fade(color, background, point.magnitude));
			}
			for (int piece = 0; piece < Pieces; piece++)
			{
				lines.Add(start + piece);
				lines.Add(start + piece + 1);
			}
		}

		private static Color Fade(Color color, Color background, float distance)
		{
			return Color.Lerp(color, background, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(Radius * 0.3f, Radius, distance)));
		}

		private static void Frustum(Mesh mesh, float fov, float aspect, Color color)
		{
			const float depth = 0.35f;
			float height = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) * depth;
			float width = height * aspect;
			var points = new[]
			{
				Vector3.zero,
				new Vector3(-width, -height, depth), new Vector3(width, -height, depth), new Vector3(width, height, depth), new Vector3(-width, height, depth),
				new Vector3(-width * 0.4f, height * 1.1f, depth), new Vector3(0, height * 1.45f, depth), new Vector3(width * 0.4f, height * 1.1f, depth)
			};
			var tints = new Color[points.Length];
			for (int i = 0; i < tints.Length; i++)
			{
				tints[i] = color;
			}
			mesh.Clear();
			mesh.vertices = points;
			mesh.colors = tints;
			mesh.SetIndices(new[] { 0, 1, 0, 2, 0, 3, 0, 4, 1, 2, 2, 3, 3, 4, 4, 1, 5, 6, 6, 7 }, MeshTopology.Lines, 0);
			mesh.RecalculateBounds();
		}
	}
}
