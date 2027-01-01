using UnityEngine;

namespace DockRotate
{
	public struct ConfigurableJointManager
	{
		// local space:
		// defined by joint.transform.

		// joint space:
		// origin is joint.anchor;
		// right is joint.axis;
		// up is joint.secondaryAxis;
		// anchor, axis and secondaryAxis are defined in local space.

		private ConfigurableJoint joint;
		private Quaternion localToJoint, jointToLocal;
		public Quaternion tgtRot0;
		public Vector3 tgtPos0;

		public void setup(ConfigurableJoint joint)
		{
			this.joint = joint;
			setup();
		}

		public void setup()
		{
			// the jointToLocal rotation turns Vector3.right (1, 0, 0) to axis
			// and Vector3.up (0, 1, 0) to secondaryAxis

			// jointToLocal * v means:
			// vector v expressed in joint space
			// result is same vector in local space

			// source: https://answers.unity.com/questions/278147/how-to-use-target-rotation-on-a-configurable-joint.html

			Vector3 right = joint.axis.normalized;
			Vector3 forward = Vector3.Cross(joint.axis, joint.secondaryAxis).normalized;
			Vector3 up = Vector3.Cross(forward, right).normalized;
			jointToLocal = Quaternion.LookRotation(forward, up);

			localToJoint = jointToLocal.inverse();

			tgtPos0 = joint.targetPosition;
			if (tgtPos0 != Vector3.zero)
				Extensions.log("JointManager: tgtPos0 = " + tgtPos0.desc());

			tgtRot0 = joint.targetRotation;
			if (tgtRot0 != Quaternion.identity)
				Extensions.log("JointManager: tgtRot0 = " + tgtRot0.desc());
		}

		// Setting axis and secondaryAxis on a live joint used to move the joint's rest
		// pose. Newer Unity versions (seen in KSP Retooled, Unity 6000.7) ignore it, and
		// the joint violently snaps back as soon as targetRotation is reset.
		// On those versions the joint must be rebuilt to change its rest pose.
		public static readonly bool needsRebuild = !Application.unityVersion.StartsWith("2019.");

		public void rebuild(Vector3 hostPos, Quaternion hostRot)
		// hostPos and hostRot are the world pose the joint must hold
		// with targetRotation = tgtRot0 and targetPosition = tgtPos0
		{
			Rigidbody body = joint.connectedBody;
			if (!body)
				return;

			Transform t = joint.transform;
			Vector3 savedPos = t.position;
			Quaternion savedRot = t.rotation;

			// the rest pose is the one with no target rotation: undo tgtRot0 around the anchor
			Vector3 anchor = Vector3.Scale(joint.anchor, t.lossyScale);
			Quaternion restRot = hostRot * J2Lr(tgtRot0);
			Vector3 restPos = hostPos + hostRot * anchor - restRot * anchor;

			// reconnecting takes the current transforms as rest pose,
			// so joint flexing would be made permanent without this temporary move
			t.SetPositionAndRotation(restPos, restRot);
			Vector3 connectedAnchor = joint.connectedAnchor;
			joint.targetRotation = tgtRot0;
			joint.targetPosition = tgtPos0;
			joint.connectedBody = null;
			joint.connectedBody = body;
			joint.connectedAnchor = connectedAnchor;
			t.SetPositionAndRotation(savedPos, savedRot);
		}

		public void setPosition(Vector3 position)
		{
			joint.targetPosition = tgtPos0 + L2Jd(position);
		}

		public void setRotation(float angle, Vector3 axis, Vector3 node)
		// axis and node are in local space
		{
			Quaternion jointRotation = L2Jr(axis.rotation(angle));
			Vector3 jointNode = L2Jp(node);
			joint.targetRotation = tgtRot0 * jointRotation;
			joint.targetPosition = jointRotation * (tgtPos0 - jointNode) + jointNode;
		}

		public Vector3 L2Jd(Vector3 v)
		{
			return localToJoint * v;
		}

		public Vector3 J2Ld(Vector3 v)
		{
			return jointToLocal * v;
		}

		public Vector3 L2Jp(Vector3 v)
		{
			return localToJoint * (v - joint.anchor);
		}

		public Vector3 J2Lp(Vector3 v)
		{
			return jointToLocal * v + joint.anchor;
		}

		public Quaternion L2Jr(Quaternion r)
		{
			return localToJoint * r * jointToLocal;
		}

		public Quaternion J2Lr(Quaternion r)
		{
			return jointToLocal * r * localToJoint;
		}
	}
}

