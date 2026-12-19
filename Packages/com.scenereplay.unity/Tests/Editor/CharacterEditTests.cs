using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterEditTests
    {
        private GameObject root;
        private Mesh mesh;
        private int group;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Character");
            root.transform.rotation = Quaternion.Euler(13,37,-9);
            Undo.IncrementCurrentGroup();
            group = Undo.GetCurrentGroup();
        }

        [TearDown]
        public void TearDown()
        {
            Undo.FlushUndoRecordObjects();
            Undo.RevertAllDownToGroup(group);
            Undo.IncrementCurrentGroup();
            Object.DestroyImmediate(root);
            if (mesh != null) Object.DestroyImmediate(mesh);
        }

        private Transform Joint(string name, Transform parent, float x, float y, float z = 0)
        {
            var joint = new GameObject(name).transform;
            joint.SetParent(parent,false);
            joint.localPosition = new Vector3(x,y,z);
            return joint;
        }

        private JArray Apply(string edits) => UnityCharacterEdits.Apply(root,JArray.Parse(edits));

        [Test]
        public void ProportionsScaleBothSidesAndHelpersWithoutScalingHands()
        {
            var hips = Joint("Hips",root.transform,0,1);
            var spine = Joint("Spine",hips,0,0.3f);
            var chest = Joint("Chest",spine,0,0.2f);
            var neck = Joint("Neck",chest,0,0.1f);
            Transform Arm(string side, float sign)
            {
                var arm = Joint(side+"UpperArm",chest,sign*0.2f,0);
                var twist = Joint(side+"Twist",arm,sign*0.1f,0);
                var elbow = Joint(side+"LowerArm",twist,sign*0.2f,0);
                return Joint(side+"Hand",elbow,sign*0.25f,0);
            }
            var left = Arm("Left",-1);
            var right = Arm("Right",1);
            var result = Apply(@"[{'kind':'armLength','factor':1.2},{'kind':'torsoLength','factor':1.5},
                {'kind':'shoulderWidth','factor':0.75}]");
            Assert.AreEqual(3,result.Count);
            Assert.AreEqual(0.36f,(float)result[0]["after"][0],1e-5f);
            Assert.AreEqual(0.3f,(float)result[0]["after"][3],1e-5f);
            Assert.AreEqual(0.3f,(float)result[2]["after"][0],1e-5f);
            Assert.AreEqual(0.9f,Vector3.Distance(neck.position,hips.position),1e-5f);
            Assert.AreEqual(1.62f,Vector3.Distance(left.position,right.position),1e-5f);
            Assert.Less(Vector3.Distance(Vector3.one,left.lossyScale),1e-5f);
            Assert.AreEqual(-0.12f,left.parent.parent.localPosition.x,1e-5f);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreEqual(1.5f,Vector3.Distance(left.position,right.position),1e-5f);
            Assert.AreEqual(0.6f,Vector3.Distance(neck.position,hips.position),1e-5f);
        }

        [Test]
        public void MixedPoseAndLengthHoldEachFootInWorldSpace()
        {
            root.transform.localScale = new Vector3(1.5f,2,1.2f);
            var hips = Joint("Hips",root.transform,0,1);
            var l = Joint("LeftUpperLeg",hips,-0.1f,0);
            var r = Joint("RightUpperLeg",hips,0.1f,0);
            var lf = Joint("LeftFoot",Joint("LeftLowerLeg",l,0,-0.5f,0.1f),0,-0.5f,-0.1f);
            var rf = Joint("RightFoot",Joint("RightLowerLeg",r,0,-0.5f),0,-0.45f);
            var left = lf.position;
            var right = rf.position;
            var result = Apply(@"[{'kind':'pose','bone':'LeftFoot','euler':[5,0,0],'mirror':true},
                {'kind':'legLength','factor':1.25}]");
            Assert.Less(Vector3.Distance(left,lf.position),1e-5f);
            Assert.Less(Vector3.Distance(right,rf.position),1e-5f);
            Assert.AreEqual(1.24375f,hips.localPosition.y,1e-5f);
            Assert.Less((float)result[1]["footDrift"],1e-5f);
            Assert.AreEqual(1.125f,(float)result[1]["after"][3],1e-5f);
            Assert.AreEqual(5,Quaternion.Angle(rf.localRotation,Quaternion.identity),0.001f);
        }

        [Test]
        public void MirrorsAnIncrementAcrossDifferentLocalBindAxes()
        {
            var a = Joint("LeftHand",root.transform,-1,0);
            var b = Joint("RightHand",root.transform,1,0);
            var originalA = a.localRotation = Quaternion.Euler(0,90,0);
            var originalB = b.localRotation = Quaternion.Euler(0,0,70);
            var result = Apply("[{'kind':'pose','bone':'LeftHand','euler':[20,0,0],'mirror':true}]");
            Assert.AreEqual(2,result[0]["rotations"].Count());
            Assert.Less(Quaternion.Angle(originalA*Quaternion.Euler(20,0,0),a.localRotation),0.05f);
            Assert.Less(Quaternion.Angle(Quaternion.Euler(0,0,20)*originalB,b.localRotation),0.05f);
        }

        [Test]
        public void ExpressionNeedsAUniqueSkinAndNeverMutatesTheSharedMesh()
        {
            mesh = new Mesh { vertices = new[] { Vector3.zero,Vector3.right,Vector3.up }, triangles = new[] { 0,1,2 } };
            mesh.AddBlendShapeFrame("Smile",100,new[] { Vector3.up,Vector3.zero,Vector3.zero },null,null);
            mesh.AddBlendShapeFrame("Blink",1,new[] { Vector3.zero,Vector3.down,Vector3.zero },null,null);
            var head = Joint("Head",root.transform,0,1);
            var face = Joint("Face",head,0,0).gameObject.AddComponent<SkinnedMeshRenderer>();
            var other = Joint("Other",root.transform,1,0).gameObject.AddComponent<SkinnedMeshRenderer>();
            face.sharedMesh = other.sharedMesh = mesh;
            Assert.Throws<ArgumentException>(() => Apply("[{'kind':'blendShape','name':'Smile','weight':77}]"));
            Assert.Throws<ArgumentException>(() => Apply("[{'kind':'blendShape','name':'Blink','weight':77,'renderer':'Face'}]"));
            var result = Apply(@"[{'kind':'pose','bone':'Head','euler':[0,10,0]},
                {'kind':'blendShape','name':'Smile','renderer':'Head/Face','weight':77}]");
            Assert.AreEqual(77,(float)result[1]["after"]);
            Assert.AreEqual(77,face.GetBlendShapeWeight(0));
            Assert.AreEqual(0,other.GetBlendShapeWeight(0));
            Assert.AreSame(mesh,face.sharedMesh);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreEqual(0,face.GetBlendShapeWeight(0));
            Assert.AreEqual(Quaternion.identity,head.localRotation);
        }

        [Test]
        public void ADetachedHandCannotBeEditedAsPartOfAnArm()
        {
            foreach (var side in new[] { "Left","Right" })
            {
                var upper = Joint(side+"UpperArm",root.transform,1,0);
                var lower = Joint(side+"LowerArm",upper,1,0);
                Joint(side+"Hand",side == "Left" ? lower : root.transform,1,0);
            }
            Assert.Throws<ArgumentException>(() => Apply("[{'kind':'armLength','factor':1.1}]"));
        }

        [TestCase("{'kind':'armLength','factor':2.001}")]
        [TestCase("{'kind':'torsoLength','factor':'1'}")]
        [TestCase("{'kind':'legLength','factor':NaN}")]
        [TestCase("{'kind':'pose','bone':'0','euler':[1,2,3]}")]
        [TestCase("{'kind':'pose','bone':'Hips','euler':[1,2,3],'mirror':true}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[1,2,3],'mirror':true}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[1,2,3],'mirror':1}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[181,2,3]}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[1,2,3,4]}")]
        [TestCase("{'kind':'pose','bone':'LeftHand','euler':[1,2,3],'extra':false}")]
        [TestCase("{'kind':'blendShape','name':'Smile','weight':101}")]
        public void RejectsBadRequestsBeforeWritingEarlierEdits(string invalid)
        {
            var hips = Joint("Hips",root.transform,0,1);
            Joint("LeftHand",hips,1,0);
            Assert.Throws<ArgumentException>(() =>
                Apply("[{'kind':'pose','bone':'Hips','euler':[0,20,0]}," + invalid + "]"));
            Assert.AreEqual(Quaternion.identity,hips.localRotation);
        }

        [Test]
        public void LimitsRejectRepeatedTargetsAndExcessiveBatches()
        {
            Joint("Head",root.transform,0,1);
            var pose = JObject.Parse("{'kind':'pose','bone':'Head','euler':[0,10,0]}");
            Assert.Throws<ArgumentException>(() => UnityCharacterEdits.Apply(root,new JArray()));
            Assert.Throws<ArgumentException>(() => UnityCharacterEdits.Apply(root,new JArray(pose,pose)));
            var tooMany = new JArray(Enumerable.Repeat(pose,33));
            StringAssert.Contains("limit",Assert.Throws<ArgumentException>(() => UnityCharacterEdits.Apply(root,tooMany)).Message);
        }
    }
}
