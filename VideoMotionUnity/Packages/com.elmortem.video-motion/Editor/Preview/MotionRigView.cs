using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace VideoMotion
{
	public sealed class MotionRigView : IDisposable
	{
		public readonly GameObject Root;
		public readonly Transform[] Bones;
		public readonly Mesh Mesh;
		public readonly Mesh PosedMesh;
		public readonly Material Material;
		private readonly MotionRig rig;
		private readonly GameObject body;
		private readonly GameObject posedBody;
		private readonly SkinnedMeshRenderer skin;
		private readonly Transform[] sticks;
		private readonly Material skeletonMaterial;

		public MotionRigView(MotionRig data, Color color, bool editorPreview = false)
		{
			rig = data;
			Root = new GameObject("MHR") { hideFlags = HideFlags.HideAndDontSave };
			Bones = new Transform[rig.Parents.Length];
			sticks = new Transform[Bones.Length];
			Material = MakeMaterial(color);
			skeletonMaterial = MakeMaterial(Color.Lerp(color, Color.white, 0.3f));
			for (int j = 0; j < Bones.Length; j++)
			{
				var bone = new GameObject(rig.Names[j]) { hideFlags = HideFlags.HideAndDontSave };
				bone.transform.SetParent(rig.Parents[j] < 0 ? Root.transform : Bones[rig.Parents[j]], false);
				bone.transform.position = rig.BindPositions[j];
				bone.transform.rotation = rig.BindRotations[j];
				Bones[j] = bone.transform;
				if (rig.Parents[j] >= 0)
				{
					GameObject stick = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
					stick.hideFlags = HideFlags.HideAndDontSave;
					stick.name = "Bone " + rig.Names[j];
					UnityEngine.Object.DestroyImmediate(stick.GetComponent<Collider>());
					stick.GetComponent<Renderer>().sharedMaterial = skeletonMaterial;
					stick.transform.SetParent(Root.transform, false);
					sticks[j] = stick.transform;
				}
			}
			if (rig.Vertices.Length > 0)
			{
				body = new GameObject("Body") { hideFlags = HideFlags.HideAndDontSave };
				body.transform.SetParent(Root.transform, false);
				skin = body.AddComponent<SkinnedMeshRenderer>();
				Mesh = new Mesh { name = "MHR body", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
				Mesh.vertices = rig.Vertices;
				Mesh.triangles = rig.Triangles;
				var binds = new Matrix4x4[Bones.Length];
				for (int j = 0; j < binds.Length; j++)
				{
					binds[j] = Matrix4x4.TRS(rig.BindPositions[j], rig.BindRotations[j], Vector3.one).inverse;
				}
				Mesh.bindposes = binds;
				var weights = new BoneWeight[rig.Vertices.Length];
				for (int i = 0; i < weights.Length; i++)
				{
					int k = i * 4;
					weights[i] = new BoneWeight { boneIndex0 = rig.SkinJoints[k], boneIndex1 = rig.SkinJoints[k + 1], boneIndex2 = rig.SkinJoints[k + 2], boneIndex3 = rig.SkinJoints[k + 3], weight0 = rig.SkinWeights[k], weight1 = rig.SkinWeights[k + 1], weight2 = rig.SkinWeights[k + 2], weight3 = rig.SkinWeights[k + 3] };
				}
				Mesh.boneWeights = weights;
				Mesh.RecalculateNormals();
				Mesh.RecalculateBounds();
				skin.sharedMesh = Mesh;
				skin.bones = Bones;
				skin.rootBone = Bones[0];
				skin.sharedMaterial = Material;
				skin.quality = SkinQuality.Bone4;
				skin.updateWhenOffscreen = true;
				if (editorPreview)
				{
					skin.enabled = false;
					PosedMesh = new Mesh { name = "MHR posed preview", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
					PosedMesh.MarkDynamic();
					posedBody = new GameObject("Body preview") { hideFlags = HideFlags.HideAndDontSave };
					posedBody.transform.SetParent(Root.transform, false);
					posedBody.AddComponent<MeshFilter>().sharedMesh = PosedMesh;
					posedBody.AddComponent<MeshRenderer>().sharedMaterial = Material;
				}
			}
		}

		public void Apply(MotionFrame frame, bool showBody, bool showBones)
		{
			Root.SetActive(frame.Valid);
			if (!frame.Valid)
			{
				return;
			}
			if (body != null)
			{
				body.SetActive(showBody);
			}
			for (int j = 0; j < Bones.Length; j++)
			{
				Bones[j].SetPositionAndRotation(frame.Positions[j], frame.Rotations[j]);
				int parent = rig.Parents[j];
				if (parent < 0)
				{
					continue;
				}
				Vector3 delta = frame.Positions[j] - frame.Positions[parent];
				sticks[j].gameObject.SetActive(showBones && delta.sqrMagnitude > 0.000001);
				sticks[j].position = (frame.Positions[j] + frame.Positions[parent]) * 0.5f;
				sticks[j].rotation = Quaternion.FromToRotation(Vector3.up, delta.normalized);
				sticks[j].localScale = new Vector3(0.012f, delta.magnitude * 0.5f, 0.012f);
			}
			if (posedBody != null)
			{
				posedBody.SetActive(showBody);
				if (showBody)
				{
					skin.BakeMesh(PosedMesh);
				}
			}
		}

		public static Material MakeMaterial(Color color)
		{
			Shader shader = Shader.Find("Universal Render Pipeline/Lit");
			if (shader == null)
			{
				shader = Shader.Find("Standard");
			}
			var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
			material.color = color;
			if (material.HasProperty("_BaseColor"))
			{
				material.SetColor("_BaseColor", color);
			}
			return material;
		}

		public void Dispose()
		{
			UnityEngine.Object.DestroyImmediate(Root);
			UnityEngine.Object.DestroyImmediate(Mesh);
			UnityEngine.Object.DestroyImmediate(PosedMesh);
			UnityEngine.Object.DestroyImmediate(Material);
			UnityEngine.Object.DestroyImmediate(skeletonMaterial);
		}
	}
}
