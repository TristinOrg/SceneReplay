using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterRigTests
    {
        private GameObject root;
        private Avatar avatar;

        [SetUp]
        public void SetUp() => root=new GameObject("Character");

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root);
            if (avatar!=null) Object.DestroyImmediate(avatar);
        }

        private Transform Child(string name,Transform parent=null,float x=0,float y=0,float z=0)
        {
            var t=new GameObject(name).transform;
            t.SetParent(parent==null ? root.transform : parent,false);
            t.localPosition=new Vector3(x,y,z);
            return t;
        }

        [Test]
        public void MixedSideNamesSkipHelpersAndMeasureInWorldUnits()
        {
            var spine=Child("mixamorig:Hips");
            var arm=Child("mixamorig:LeftArm",spine,-0.2f);
            var helper=Child("LeftArmTwist",arm);
            var lower=Child("forearm.L",helper,-0.3f);
            var hand=Child("J_Bip_L_Hand",lower,-0.2f);
            hand.gameObject.SetActive(false);
            var finger=Child("mixamorig1:LeftHandPinky2",hand);
            var right=Child("upper_arm.R",spine,0.2f);
            var thigh=Child("R_Thigh",spine);
            root.transform.localScale=Vector3.one*2;
            root.transform.rotation=Quaternion.Euler(10,20,30);
            var bones=UnityCharacterRig.Resolve(root);
            Assert.AreSame(arm,bones[Bone.LeftUpperArm]);
            Assert.AreSame(lower,bones[Bone.LeftLowerArm]);
            Assert.AreSame(hand,bones[Bone.LeftHand]);
            Assert.AreSame(finger,bones[Bone.LeftLittleIntermediate]);
            Assert.AreSame(right,bones[Bone.RightUpperArm]);
            Assert.AreSame(thigh,bones[Bone.RightUpperLeg]);
            var result=UnityCharacterRig.Analyze(root);
            Assert.IsTrue((bool)result["valid"],result.ToString());
            Assert.IsFalse((bool)result["complete"]);
            Assert.AreEqual(1,(float)result["measurements"]["leftArmLength"],1e-5f);
            Assert.AreEqual(0.8f,(float)result["measurements"]["shoulderWidth"],1e-5f);
            Assert.AreEqual("name",(string)result["bones"]["LeftHand"]["source"]);
            Assert.IsFalse(hand.gameObject.activeSelf);
        }

        [Test]
        public void AmbiguityAndScopeNeverSelectAnArbitraryTransform()
        {
            var selected=Child("Selected");
            Child("Head");
            Child("Head_end",selected);
            Child("LeftHand",selected);
            Child("Hand.L",selected);
            var result=UnityCharacterRig.Analyze(selected.gameObject);
            Assert.IsFalse((bool)result["valid"]);
            Assert.AreEqual(2,result["ambiguous"]["LeftHand"].Count());
            Assert.IsTrue(result["missing"].Any(t=>(string)t=="Head"));
            Assert.AreEqual(0,UnityCharacterRig.Resolve(selected.gameObject).Count);
        }

        [Test]
        public void ReportsCrossedBranchesAndConflictingLeftRightEvidence()
        {
            var hips=Child("Pelvis");
            Child("L_UpperArm",hips,-1);
            var right=Child("R_UpperArm",hips,1);
            Child("LeftForeArm",right);
            Child("LeftUpLeg",hips,0.2f);
            Child("RightUpLeg",hips,-0.2f);
            var result=UnityCharacterRig.Analyze(root);
            Assert.IsFalse((bool)result["valid"]);
            StringAssert.Contains("LeftLowerArm",result["risks"].ToString());
            StringAssert.Contains("left/right",result["risks"].ToString());
        }

        [Test]
        public void AnimatorWinsOverNameGuessOnACompleteHumanoid()
        {
            var rig=new Dictionary<Bone,Transform>();
            Transform Joint(Bone role,Transform parent,float x,float y,float z=0)
            {
                var t=Child("joint"+rig.Count,parent,x,y,z);
                rig.Add(role,t);
                return t;
            }
            var hips=Joint(Bone.Hips,null,0,1);
            var spine=Joint(Bone.Spine,hips,0,0.25f);
            var chest=Joint(Bone.Chest,spine,0,0.25f);
            var neck=Joint(Bone.Neck,chest,0,0.2f);
            var head=Joint(Bone.Head,neck,0,0.2f);
            foreach (bool left in new[] { true,false })
            {
                int side=left ? -1 : 1;
                var arm=Joint(left ? Bone.LeftUpperArm : Bone.RightUpperArm,chest,side*0.3f,0.15f);
                var elbow=Joint(left ? Bone.LeftLowerArm : Bone.RightLowerArm,arm,side*0.35f,0);
                Joint(left ? Bone.LeftHand : Bone.RightHand,elbow,side*0.25f,0);
                var thigh=Joint(left ? Bone.LeftUpperLeg : Bone.RightUpperLeg,hips,side*0.15f,-0.45f);
                var knee=Joint(left ? Bone.LeftLowerLeg : Bone.RightLowerLeg,thigh,0,-0.45f);
                Joint(left ? Bone.LeftFoot : Bone.RightFoot,knee,0,-0.4f,0.1f);
            }
            Child("Head");
            avatar=AvatarBuilder.BuildHumanAvatar(root,new HumanDescription {
                skeleton=System.Array.Empty<SkeletonBone>(),
                human=rig.Select(p=>new HumanBone { humanName=HumanTrait.BoneName[(int)p.Key],
                    boneName=p.Value.name,limit=new HumanLimit { useDefaultValues=true } }).ToArray()
            });
            Assert.IsTrue(avatar.isValid);
            var animator=root.AddComponent<Animator>();
            animator.avatar=avatar;
            animator.Rebind();
            Assert.AreSame(head,UnityCharacterRig.Resolve(root)[Bone.Head]);
            var result=UnityCharacterRig.Analyze(root);
            Assert.IsTrue((bool)result["complete"],result.ToString());
            Assert.AreEqual("humanoid",(string)result["bones"]["Head"]["source"]);
        }
    }
}
