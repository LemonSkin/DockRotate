using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using KSP.Localization;

namespace DockRotate
{
	// Replaces a couple of docked ports with a direct joint:
	//
	// newParentPart > parentPart > childPart > newChildPart
	// newParentPart > newChildPart
	//
	// Everything is checked before starting, then the weld is done in a single step,
	// so nothing can happen to the vessel halfway.

	public class JointWelder
	{
		private readonly PartJoint joint;
		private Vessel vessel;
		private Part parentPart, childPart;
		private Part newParentPart, newChildPart;
		private Vector3 newParentOffset; // in newChildPart's pristine space

		public JointWelder(PartJoint joint)
		{
			this.joint = joint;
		}

		public static bool isCandidate(PartJoint joint)
		// true if it makes sense to show the weld command
		{
			return joint && joint.Host && joint.Target
				&& joint == joint.Host.attachJoint && joint.Host.parent == joint.Target
				&& joint.Host.FindModuleImplementing<ModuleDockingNode>()
				&& joint.Target.FindModuleImplementing<ModuleDockingNode>();
		}

		/******** checks ********/

		public string check()
		// returns null if the weld is possible, or the localized reason why it's not
		{
			if (!isCandidate(joint) || !joint.safetyCheck())
				return reason("not_docked");

			childPart = joint.Host;
			parentPart = joint.Target;
			vessel = childPart.vessel;

			if (vessel.packed || TimeWarp.CurrentRate != 1f)
				return reason("timewarp");
			if (vessel.LandedOrSplashed)
				return reason("landed");
			if (vessel.geeForce > 0.1)
				return reason("accelerating");

			if (childPart.protoModuleCrew.Count > 0 || parentPart.protoModuleCrew.Count > 0)
				return reason("crew");

			if (!parentPart.parent)
				return reason("root");
			if (childPart.children.Count != 1 || parentPart.children.Count != 1)
				return reason("not_in_line");
			newChildPart = childPart.children[0];
			newParentPart = parentPart.parent;

			AttachNode childNode = inLineNode(childPart, newChildPart);
			AttachNode parentNode = inLineNode(parentPart, newParentPart);
			if (childNode == null || parentNode == null)
				return reason("not_in_line");

			if (!newChildPart.hasPhysics() || !newParentPart.hasPhysics()
				|| !childPart.hasPhysics() || !parentPart.hasPhysics())
				return reason("no_physics");

			List<ModuleBaseRotate> rotors = vessel.FindPartModulesImplementing<ModuleBaseRotate>();
			for (int i = 0; i < rotors.Count; i++)
				if (rotors[i].isRotating())
					return reason("rotating");

			PartSet moving = PartSet.allPartsFromHere(newChildPart);

			for (int i = 0; i < vessel.parts.Count; i++) {
				CompoundPart link = vessel.parts[i] as CompoundPart;
				if (link && link.target && crosses(moving, link.parent, link.target))
					return reason("strut");
			}

			List<ModuleDockingNode> ports = vessel.FindPartModulesImplementing<ModuleDockingNode>();
			for (int i = 0; i < ports.Count; i++) {
				PartJoint loop = ports[i].sameVesselDockJoint;
				if (loop && loop != joint && crosses(moving, loop.Host, loop.Target))
					return reason("loop");
			}

			newParentOffset = parentNode.position.STp(parentPart, newChildPart)
				- childNode.position.STp(childPart, newChildPart);
			newParentOffset = Vector3.Project(newParentOffset,
				portAxis(childPart).STd(childPart, newChildPart));

			Vector3 move = newParentOffset.STd(newChildPart, newParentPart).Td(newParentPart.T(), null);
			string obstacle = findObstacle(moving, move);
			if (obstacle != null)
				return reason("obstacle", obstacle);

			return null;
		}

		private static string reason(string id, string arg = "")
		{
			return Localizer.Format("#DCKROT_weld_" + id, arg);
		}

		private bool crosses(PartSet moving, Part p1, Part p2)
		// true if it links parts that are going to move relative to each other, or to be removed
		{
			if (!p1 || !p2)
				return false;
			return p1 == childPart || p1 == parentPart
				|| p2 == childPart || p2 == parentPart
				|| moving.contains(p1) != moving.contains(p2);
		}

		private static Vector3 portAxis(Part port)
		{
			ModuleDockingNode mdn = port.FindModuleImplementing<ModuleDockingNode>();
			return Vector3.forward.Td(mdn.T(), port.T());
		}

		private static AttachNode inLineNode(Part port, Part other)
		// returns the node of port attached to other, only if it's opposite to the docking side
		{
			if (stackNode(other, port) == null)
				return null;
			AttachNode node = stackNode(port, other);
			if (node == null || Vector3.Dot(node.orientation.normalized, portAxis(port).normalized) > -0.99f)
				return null;
			return node;
		}

		private static AttachNode stackNode(Part part, Part other)
		{
			for (int i = 0; i < part.attachNodes.Count; i++) {
				AttachNode n = part.attachNodes[i];
				if (n != null && n != part.srfAttachNode && n.attachedPart == other)
					return n;
			}
			return null;
		}

		private string findObstacle(PartSet moving, Vector3 move)
		// name of a foreign vessel that would overlap with the parts to be moved
		{
			foreach (Part part in moving.Values) {
				Collider[] cols = part.GetComponentsInChildren<Collider>();
				for (int i = 0; i < cols.Length; i++) {
					Collider c = cols[i];
					if (!c.enabled || c.isTrigger)
						continue;
					Collider[] near = Physics.OverlapBox(c.bounds.center + move, c.bounds.extents);
					for (int j = 0; j < near.Length; j++) {
						if (near[j].isTrigger)
							continue;
						Part other = near[j].GetComponentInParent<Part>();
						if (!other || other.vessel == vessel || isCarried(moving, other.vessel))
							continue;
						if (Physics.ComputePenetration(
							c, c.transform.position + move, c.transform.rotation,
							near[j], near[j].transform.position, near[j].transform.rotation,
							out Vector3 dir, out float dist))
							return other.vessel.GetDisplayName();
					}
				}
			}
			return null;
		}

		private static bool isCarried(PartSet moving, Vessel v)
		// true for a Kerbal on a ladder of the parts to be moved
		{
			KerbalEVA EVA = v.isEVA ? v.evaController : null;
			return EVA && EVA.OnALadder && EVA.LadderPart && moving.contains(EVA.LadderPart);
		}

		/******** execution ********/

		public bool start(KerbalEVA EVA)
		{
			string err = check();
			if (err != null) {
				refuse(err);
				return false;
			}

			VesselMotionManager vmm = VesselMotionManager.get(vessel);
			if (!vmm || vmm.welding)
				return false;
			vmm.welding = true;
			// run by the vessel, because the ports are going to be destroyed
			vmm.StartCoroutine(doWeld(vmm, EVA));
			return true;
		}

		private static void refuse(string err)
		{
			log("REFUSED: " + err);
			message("#DCKROT_weld_refused", err);
		}

		private static void message(string id, string arg = "")
		{
			ScreenMessages.PostScreenMessage(Localizer.Format(id, arg), 8f, ScreenMessageStyle.UPPER_CENTER);
		}

		private IEnumerator doWeld(VesselMotionManager vmm, KerbalEVA EVA)
		{
			if (EVA && !EVA.OnALadder) { // no weld animation on ladders
				// don't aim at the ports, they won't be there at the end of the animation
				EVA.Weld(newParentPart);
				yield return new WaitForSeconds(2f);
			}

			// this resumes after Update(): joints destroyed here
			// are really gone before the next physics step

			yield return null;

			string err = check(); // things may have changed during the animation
			if (err != null) {
				vmm.welding = false;
				refuse(err);
				yield break;
			}

			int expectedParts = vessel.parts.Count - 2;
			bool failed = false;
			try {
				weldNow();
			} catch (Exception e) {
				log("EXCEPTION: " + e);
				failed = true;
			}

			for (int i = 0; i < 5; i++)
				yield return new WaitForFixedUpdate();
			vmm.welding = false;

			if (!failed)
				failed = !verify(expectedParts);
			log(failed ? "FAILED!" : "WELDED!");
			message(failed ? "#DCKROT_weld_failed" : "#DCKROT_weld_done");
		}

		private void weldNow()
		{
			log("WELDING " + parentPart.desc() + " " + childPart.desc()
				+ ", offset " + newParentOffset.magnitude.ToString("F3"));

			// KJR and autostrut joints would fight against the new position

			vessel.KJRNextCycleAllAutoStrut();
			for (int i = 0; i < vessel.parts.Count; i++)
				vessel.parts[i].ReleaseAutoStruts();

			propagateOffset(newChildPart, newParentOffset.STd(newChildPart, vessel.rootPart));
			moveParts();
			rewireTree();
			rewireNodes();

			// both parts are now in their exact relative position, so flexing isn't made permanent
			newChildPart.CreateAttachJoint(AttachModes.STACK);

			childPart.Die();
			parentPart.Die();

			vessel.CycleAllAutoStrut();
			vessel.KJRNextCycleAllAutoStrut();
		}

		private static void propagateOffset(Part part, Vector3 offset)
		{
			part.orgPos += offset;
			for (int i = 0; i < part.children.Count; i++)
				propagateOffset(part.children[i], offset);
		}

		private void moveParts()
		// moves newChildPart to its new pristine position relative to newParentPart,
		// and everything attached to it rigidly along
		{
			Transform pt = newParentPart.T();
			Quaternion orgToWorld = pt.rotation * newParentPart.orgRot.inverse();
			Vector3 newPos = pt.position + orgToWorld * (newChildPart.orgPos - newParentPart.orgPos);
			Quaternion newRot = orgToWorld * newChildPart.orgRot;

			Vector3 oldPos = newChildPart.T().position;
			Quaternion rot = newRot * newChildPart.T().rotation.inverse();
			Vector3 angVel = newParentPart.rb.angularVelocity;

			PartSet moving = PartSet.allPartsFromHere(newChildPart);
			List<Part> parts = new List<Part>(moving.Values);
			List<Vessel> loaded = FlightGlobals.VesselsLoaded;
			for (int i = 0; i < loaded.Count; i++)
				if (isCarried(moving, loaded[i]))
					parts.Add(loaded[i].rootPart);

			for (int i = 0; i < parts.Count; i++) {
				Part part = parts[i];
				if (part.physicalSignificance != Part.PhysicalSignificance.FULL || !part.rb)
					continue; // moves with its parent
				Transform t = part.T();
				Vector3 from = t.position;
				Vector3 to = rot * (from - oldPos) + newPos;
				t.SetPositionAndRotation(to, rot * t.rotation);
				part.rb.velocity += Vector3.Cross(angVel, to - from);
			}
		}

		private void rewireTree()
		// only touches the welded link: other children of newParentPart must be kept
		{
			childPart.children.Remove(newChildPart);
			newChildPart.parent = newParentPart;
			newParentPart.children.Add(newChildPart);
		}

		private void rewireNodes()
		{
			rewireNode(stackNode(newChildPart, childPart), newParentPart);
			rewireNode(stackNode(newParentPart, parentPart), newChildPart);
		}

		private static void rewireNode(AttachNode node, Part part)
		{
			node.attachedPart = part;
			node.attachedPartId = part.flightID;
		}

		private bool verify(int expectedParts)
		{
			bool ok = true;

			if (!vessel || !newChildPart || !newParentPart) {
				log("VERIFY: parts are missing");
				return false;
			}

			if (vessel.parts.Count != expectedParts) {
				log("VERIFY: " + vessel.parts.Count + " parts, expected " + expectedParts);
				ok = false;
			}

			PartSet tree = PartSet.allPartsFromHere(vessel.rootPart);
			for (int i = 0; i < vessel.parts.Count; i++) {
				Part p = vessel.parts[i];
				bool attached = p == vessel.rootPart || p.parent && p.parent.children.Contains(p)
					&& (p.physicalSignificance != Part.PhysicalSignificance.FULL || p.attachJoint);
				if (!tree.contains(p) || !attached) {
					log("VERIFY: " + p.desc() + " is not attached");
					ok = false;
				}
			}

			Vector3 pos = newChildPart.T().position.Tp(null, newParentPart.T());
			Vector3 org = Vector3.zero.STp(newChildPart, newParentPart);
			float err = (pos - org).magnitude;
			log("VERIFY: position error " + err.ToString("F4"));
			if (err > 0.1f)
				ok = false;

			return ok;
		}

		private static bool log(string msg1, string msg2 = "")
		{
			return Extensions.log(nameof(JointWelder) + ": " + msg1, msg2);
		}
	}
}
