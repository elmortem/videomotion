using System;
using System.Collections.Generic;
using UnityEngine;

namespace VideoMotion
{
	public static class MotionMath
	{
		public static MotionFrame Sample(MotionClipData clip, double time, double maxGap = 0.2)
		{
			if (clip == null || clip.Frames.Length == 0 || time < -0.0001 || time > clip.Duration + 0.0001)
			{
				return new MotionFrame { Time = time };
			}
			int low = 0;
			int high = clip.Frames.Length - 1;
			while (low < high)
			{
				int mid = (low + high) / 2;
				if (clip.Frames[mid].Time < time)
				{
					low = mid + 1;
				}
				else
				{
					high = mid;
				}
			}
			int right = low;
			int left = Math.Max(0, right - 1);
			if (Math.Abs(clip.Frames[right].Time - time) < 0.00001 && clip.Frames[right].Valid)
			{
				return Copy(clip.Frames[right]);
			}
			while (left >= 0 && !clip.Frames[left].Valid)
			{
				left--;
			}
			while (right < clip.Frames.Length && !clip.Frames[right].Valid)
			{
				right++;
			}
			if (left < 0 || right >= clip.Frames.Length || clip.Frames[right].Time - clip.Frames[left].Time > maxGap)
			{
				return new MotionFrame { Time = time };
			}
			MotionFrame a = clip.Frames[left];
			MotionFrame b = clip.Frames[right];
			float t = b.Time <= a.Time ? 0 : (float)((time - a.Time) / (b.Time - a.Time));
			MotionFrame result = Copy(a);
			result.Time = time;
			result.SourceTime = a.SourceTime + (b.SourceTime - a.SourceTime) * t;
			for (int j = 0; j < result.Positions.Length; j++)
			{
				result.Positions[j] = Vector3.Lerp(a.Positions[j], b.Positions[j], t);
				result.Rotations[j] = Quaternion.Slerp(a.Rotations[j], b.Rotations[j], t).normalized;
			}
			return result;
		}

		public static MotionFrame Copy(MotionFrame frame)
		{
			return new MotionFrame { Time = frame.Time, SourceTime = frame.SourceTime, Valid = frame.Valid, Positions = (Vector3[])frame.Positions.Clone(), Rotations = (Quaternion[])frame.Rotations.Clone() };
		}

		public static void Align(MotionClipData a, MotionClipData b, MergeSettings settings)
		{
			a.Validate();
			b.Validate();
			MatchRig(a.Rig, b.Rig);
			var target = new List<Vector3>();
			var source = new List<Vector3>();
			int stride = Math.Max(1, a.Frames.Length / 180);
			for (int f = 0; f < a.Frames.Length; f += stride)
			{
				MotionFrame fa = a.Frames[f];
				MotionFrame fb = Sample(b, fa.Time);
				if (!fa.Valid || !fb.Valid)
				{
					continue;
				}
				for (int j = 1; j < a.Rig.Parents.Length; j++)
				{
					int parent = a.Rig.Parents[j];
					if (parent < 0 || Vector3.Distance(a.Rig.BindPositions[j], a.Rig.BindPositions[parent]) < 0.06f)
					{
						continue;
					}
					target.Add(fa.Positions[j]);
					source.Add(fb.Positions[j]);
				}
			}
			var fit = new MergeSettings();
			FitSimilarity(source.ToArray(), target.ToArray(), fit);
			settings.Rotation = fit.Rotation;
			settings.Translation = fit.Translation;
			settings.Scale = fit.Scale;
			settings.Residual = fit.Residual;
			settings.Aligned = true;
		}

		public static void FitSimilarity(Vector3[] source, Vector3[] target, MergeSettings result)
		{
			if (source.Length != target.Length || source.Length < 6)
			{
				throw new InvalidOperationException("At least six shared body observations are required to align cameras.");
			}
			var weights = new double[source.Length];
			var errors = new float[source.Length];
			for (int i = 0; i < weights.Length; i++)
			{
				weights[i] = 1;
			}
			for (int iteration = 0; iteration < 5; iteration++)
			{
				Vector3 centerS = Vector3.zero;
				Vector3 centerT = Vector3.zero;
				double total = 0;
				for (int i = 0; i < source.Length; i++)
				{
					centerS += source[i] * (float)weights[i];
					centerT += target[i] * (float)weights[i];
					total += weights[i];
				}
				centerS /= (float)total;
				centerT /= (float)total;
				var s = new double[3, 3];
				double variance = 0;
				Vector3 furthest = Vector3.zero;
				float spread = 0;
				for (int i = 0; i < source.Length; i++)
				{
					Vector3 x = source[i] - centerS;
					Vector3 y = target[i] - centerT;
					variance += weights[i] * x.sqrMagnitude;
					if (x.sqrMagnitude > furthest.sqrMagnitude)
					{
						furthest = x;
					}
					for (int row = 0; row < 3; row++)
					{
						for (int col = 0; col < 3; col++)
						{
							s[row, col] += weights[i] * x[row] * y[col];
						}
					}
				}
				foreach (Vector3 point in source)
				{
					spread = Mathf.Max(spread, Vector3.Cross(furthest.normalized, point - centerS).magnitude);
				}
				if (variance / total < 0.0001 || spread < 0.01f)
				{
					throw new InvalidOperationException("Camera alignment is degenerate: use a range with visible torso and limbs.");
				}
				double trace = s[0, 0] + s[1, 1] + s[2, 2];
				var n = new double[4, 4]
				{
					{trace, s[1,2]-s[2,1], s[2,0]-s[0,2], s[0,1]-s[1,0]},
					{s[1,2]-s[2,1], s[0,0]-s[1,1]-s[2,2], s[0,1]+s[1,0], s[0,2]+s[2,0]},
					{s[2,0]-s[0,2], s[0,1]+s[1,0], -s[0,0]+s[1,1]-s[2,2], s[1,2]+s[2,1]},
					{s[0,1]-s[1,0], s[0,2]+s[2,0], s[1,2]+s[2,1], -s[0,0]-s[1,1]+s[2,2]}
				};
				result.Rotation = LargestQuaternion(n);
				double numerator = 0;
				for (int i = 0; i < source.Length; i++)
				{
					numerator += weights[i] * Vector3.Dot(target[i] - centerT, result.Rotation * (source[i] - centerS));
				}
				result.Scale = (float)(numerator / variance);
				if (!MotionClipData.Finite(result.Scale) || result.Scale < 0.25f || result.Scale > 4)
				{
					throw new InvalidOperationException("Implausible camera scale. Check matching person and synchronization.");
				}
				result.Translation = centerT - result.Rotation * centerS * result.Scale;
				double squared = 0;
				for (int i = 0; i < source.Length; i++)
				{
					errors[i] = Vector3.Distance(target[i], result.Rotation * source[i] * result.Scale + result.Translation);
					squared += weights[i] * errors[i] * errors[i];
				}
				result.Residual = (float)Math.Sqrt(squared / total);
				float[] sorted = (float[])errors.Clone();
				Array.Sort(sorted);
				float huber = Mathf.Max(0.01f, sorted[sorted.Length / 2] * 1.5f);
				for (int i = 0; i < weights.Length; i++)
				{
					weights[i] = errors[i] <= huber ? 1 : huber / errors[i];
				}
			}
		}

		private static Quaternion LargestQuaternion(double[,] matrix)
		{
			var vectors = new double[4, 4];
			for (int i = 0; i < 4; i++)
			{
				vectors[i, i] = 1;
			}
			for (int iteration = 0; iteration < 64; iteration++)
			{
				int p = 0;
				int q = 1;
				for (int i = 0; i < 4; i++)
				{
					for (int j = i + 1; j < 4; j++)
					{
						if (Math.Abs(matrix[i, j]) > Math.Abs(matrix[p, q]))
						{
							p = i;
							q = j;
						}
					}
				}
				if (Math.Abs(matrix[p, q]) < 1e-12)
				{
					break;
				}
				double angle = 0.5 * Math.Atan2(2 * matrix[p, q], matrix[q, q] - matrix[p, p]);
				double c = Math.Cos(angle);
				double s = Math.Sin(angle);
				for (int k = 0; k < 4; k++)
				{
					double mp = matrix[k, p];
					double mq = matrix[k, q];
					matrix[k, p] = c * mp - s * mq;
					matrix[k, q] = s * mp + c * mq;
					double vp = vectors[k, p];
					double vq = vectors[k, q];
					vectors[k, p] = c * vp - s * vq;
					vectors[k, q] = s * vp + c * vq;
				}
				for (int k = 0; k < 4; k++)
				{
					double mp = matrix[p, k];
					double mq = matrix[q, k];
					matrix[p, k] = c * mp - s * mq;
					matrix[q, k] = s * mp + c * mq;
				}
			}
			int best = 0;
			for (int i = 1; i < 4; i++)
			{
				if (matrix[i, i] > matrix[best, best])
				{
					best = i;
				}
			}
			return new Quaternion((float)vectors[1, best], (float)vectors[2, best], (float)vectors[3, best], (float)vectors[0, best]).normalized;
		}

		public static MotionClipData Merge(MotionClipData a, MotionClipData b, MergeSettings settings)
		{
			a.Validate();
			if (b != null)
			{
				MatchRig(a.Rig, b.Rig);
				if (!settings.Aligned)
				{
					throw new InvalidOperationException("Align cameras before merging.");
				}
			}
			var output = new MotionClipData { Rig = a.Rig, Fps = a.Fps, Fov = a.Fov, Width = a.Width, Height = a.Height, CameraPosition = a.CameraPosition, CameraRotation = a.CameraRotation, Frames = new MotionFrame[a.Frames.Length] };
			Vector3[] offsets = Offsets(a.Rig);
			for (int f = 0; f < output.Frames.Length; f++)
			{
				MotionFrame fa = Sample(a, a.Frames[f].Time);
				MotionFrame fb = b == null ? new MotionFrame() : Sample(b, fa.Time);
				if (fb.Valid)
				{
					Transform(fb, settings);
				}
				var frame = new MotionFrame { Time = fa.Time, SourceTime = a.Frames[f].SourceTime, Valid = fa.Valid || fb.Valid };
				output.Frames[f] = frame;
				if (!frame.Valid)
				{
					continue;
				}
				int count = a.Rig.Parents.Length;
				frame.Positions = new Vector3[count];
				frame.Rotations = new Quaternion[count];
				for (int j = 0; j < count; j++)
				{
					float weight = settings.JointWeights.Length == count && settings.JointWeights[j] >= 0 ? settings.JointWeights[j] : settings.WeightB;
					weight = !fb.Valid ? 0 : !fa.Valid ? 1 : Mathf.Clamp01(weight);
					int parent = a.Rig.Parents[j];
					Quaternion ra = fa.Valid ? LocalRotation(fa, a.Rig, j) : LocalRotation(fb, a.Rig, j);
					Quaternion rb = fb.Valid ? LocalRotation(fb, a.Rig, j) : ra;
					Quaternion local = Quaternion.Slerp(ra, rb, weight).normalized;
					frame.Rotations[j] = parent < 0 ? local : frame.Rotations[parent] * local;
					if (parent < 0)
					{
						Vector3 pa = fa.Valid ? fa.Positions[j] : fb.Positions[j];
						Vector3 pb = fb.Valid ? fb.Positions[j] : pa;
						frame.Positions[j] = Vector3.Lerp(pa, pb, weight);
					}
					else
					{
						frame.Positions[j] = frame.Positions[parent] + frame.Rotations[parent] * offsets[j];
					}
				}
			}
			return Smooth(output, settings.SmoothRadius);
		}

		public static MotionClipData Smooth(MotionClipData clip, int radius)
		{
			if (radius <= 0)
			{
				return clip;
			}
			MotionFrame[] input = clip.Frames;
			var output = new MotionFrame[input.Length];
			Vector3[] offsets = Offsets(clip.Rig);
			for (int f = 0; f < input.Length; f++)
			{
				MotionFrame frame = Copy(input[f]);
				output[f] = frame;
				if (!frame.Valid)
				{
					continue;
				}
				int begin = f;
				int end = f;
				while (begin > Math.Max(0, f - radius) && input[begin - 1].Valid)
				{
					begin--;
				}
				while (end < Math.Min(input.Length - 1, f + radius) && input[end + 1].Valid)
				{
					end++;
				}
				for (int j = 0; j < clip.Rig.Parents.Length; j++)
				{
					Quaternion anchor = LocalRotation(input[f], clip.Rig, j);
					Vector4 sum = Vector4.zero;
					Vector3 position = Vector3.zero;
					float total = 0;
					for (int k = begin; k <= end; k++)
					{
						float weight = Mathf.Exp(-2f * (k - f) * (k - f) / ((radius + 1) * (radius + 1)));
						Quaternion q = LocalRotation(input[k], clip.Rig, j);
						float sign = Quaternion.Dot(anchor, q) < 0 ? -1 : 1;
						sum += new Vector4(q.x, q.y, q.z, q.w) * (weight * sign);
						position += input[k].Positions[j] * weight;
						total += weight;
					}
					Quaternion local = new Quaternion(sum.x, sum.y, sum.z, sum.w).normalized;
					int parent = clip.Rig.Parents[j];
					frame.Rotations[j] = parent < 0 ? local : frame.Rotations[parent] * local;
					frame.Positions[j] = parent < 0 ? position / total : frame.Positions[parent] + frame.Rotations[parent] * offsets[j];
				}
			}
			clip.Frames = output;
			return clip;
		}

		public static Quaternion LocalRotation(MotionFrame frame, MotionRig rig, int joint)
		{
			int parent = rig.Parents[joint];
			return parent < 0 ? frame.Rotations[joint] : Quaternion.Inverse(frame.Rotations[parent]) * frame.Rotations[joint];
		}

		public static Vector3[] Offsets(MotionRig rig)
		{
			var result = new Vector3[rig.Parents.Length];
			for (int j = 0; j < result.Length; j++)
			{
				int parent = rig.Parents[j];
				result[j] = parent < 0 ? rig.BindPositions[j] : Quaternion.Inverse(rig.BindRotations[parent]) * (rig.BindPositions[j] - rig.BindPositions[parent]);
			}
			return result;
		}

		public static void Transform(MotionFrame frame, MergeSettings alignment)
		{
			for (int j = 0; j < frame.Positions.Length; j++)
			{
				frame.Positions[j] = alignment.Rotation * frame.Positions[j] * alignment.Scale + alignment.Translation;
				frame.Rotations[j] = alignment.Rotation * frame.Rotations[j];
			}
		}

		public static void MatchRig(MotionRig a, MotionRig b)
		{
			if (a.Parents.Length != b.Parents.Length)
			{
				throw new InvalidOperationException("Cameras produced different skeletons.");
			}
			for (int j = 0; j < a.Parents.Length; j++)
			{
				if (a.Parents[j] != b.Parents[j] || a.Names[j] != b.Names[j])
				{
					throw new InvalidOperationException("Camera joint mapping differs.");
				}
			}
		}
	}
}
