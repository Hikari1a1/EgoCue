using AiWorld.Agents;
using LabController = AiWorld.VisualLab.VisualLab;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace AiWorld.EditorTools
{
    public static partial class VisualLabBuilder
    {
        const string ScenePath = "Assets/Scenes/VisualLab.unity";
        const string AssetDir = "Assets/Art/VisualLab";

        [MenuItem("Visual Lab/Create demo scene")]
        public static void Build()
        {
            PlayerSettings.insecureHttpOption = InsecureHttpOption.DevelopmentOnly;
            BuildScene();
        }

        static void BuildScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            System.IO.Directory.CreateDirectory(AssetDir);
            System.IO.Directory.CreateDirectory("Assets/Scenes");
            AssetDatabase.Refresh();
            GameObject red = null, blue = null;
            Box("Floor", new Vector3(0, -.14f, 0), new Vector3(14, .28f, 14), new Color(.29f,.34f,.38f), 10);
            Box("North wall", new Vector3(0, 1.3f, 6.9f), new Vector3(14, 2.6f, .23f), new Color(.53f,.58f,.62f), 10);
            Box("East wall", new Vector3(6.9f, 1.3f, 0), new Vector3(.23f, 2.6f, 14), new Color(.47f,.53f,.59f), 10);
            Box("West wall", new Vector3(-6.9f, 1.3f, 0), new Vector3(.23f, 2.6f, 14), new Color(.47f,.53f,.59f), 10);
            Box("South wall", new Vector3(0, 1.3f, -6.9f), new Vector3(14,2.6f,.23f), new Color(.53f,.58f,.62f), 10);
            Box("Column", new Vector3(-1.02f, .43f, -1.45f), new Vector3(1.09f,.86f,1.08f), new Color(.69f,.71f,.72f), 12);
            red = Box("Red crate", new Vector3(-2.1f,.55f,1.25f),new Vector3(1.13f,1.1f,1.02f),new Color(.81f,.095f,.10f),9);
            blue = Box("Blue crate", new Vector3(2.6f,.55f,1.55f),new Vector3(1.13f,1.1f,1.02f),new Color(.06f,.35f,.92f),9);
            Box("Green table",new Vector3(2.3f,.61f,-2.15f),new Vector3(1.68f,1.22f,.65f),new Color(.12f,.59f,.32f),12);
            var playerRoot = new GameObject("Player");
            playerRoot.transform.position = new Vector3(.1f,0,3.8f);
            var marker = Box("Player (gold jacket)", Vector3.up*.9f, new Vector3(.62f,1.8f,.54f),new Color(.92f,.59f,.1f),11);
            marker.transform.SetParent(playerRoot.transform, false);
            marker.GetComponent<BoxCollider>().size = new Vector3(1.4f,1,1.4f);
            var cap = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            cap.name = "Gold player marker";
            cap.layer = 11;
            cap.transform.SetParent(playerRoot.transform, false);
            cap.transform.localPosition = Vector3.up * 1.85f;
            cap.transform.localScale = Vector3.one * .29f;
            cap.GetComponent<Renderer>().sharedMaterial = MaterialFor("Player (gold jacket)", new Color(.92f,.59f,.1f));
            playerRoot.layer = 11;
            var controller = playerRoot.AddComponent<CharacterController>();
            controller.height = 1.65f;
            controller.center = Vector3.up * .825f;
            controller.radius = .25f;
            controller.stepOffset = .22f;
            var firstPerson = new GameObject("Player view").AddComponent<Camera>();
            firstPerson.transform.SetParent(playerRoot.transform, false);
            firstPerson.transform.localPosition = Vector3.up * 1.54f;
            firstPerson.nearClipPlane = .045f;
            firstPerson.fieldOfView = 70;
            firstPerson.cullingMask &= ~(1 << 11);
            firstPerson.tag = "MainCamera";
            firstPerson.gameObject.AddComponent<AudioListener>();

            var floor = new GameObject("Navigation").AddComponent<NavMeshSurface>();
            floor.collectObjects = CollectObjects.All;
            floor.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            floor.layerMask = (1 << 10) | (1 << 12);
            floor.overrideVoxelSize = true;
            floor.voxelSize = .055f;
            floor.BuildNavMesh();
            var navPath = AssetDir + "/VisualLabNavMesh.asset";
            var previous = AssetDatabase.LoadAssetAtPath<NavMeshData>(navPath);
            if (previous) { EditorUtility.CopySerialized(floor.navMeshData, previous); floor.navMeshData = previous; }
            else AssetDatabase.CreateAsset(floor.navMeshData, navPath);

            var root = new GameObject("RadDoll");
            root.transform.position = new Vector3(0,0,-4.7f);
            var model = LoadAvatar("Assets/LocalAvatar/model.vrm", root.transform);
            foreach (var t in model.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 8;
            var avatar = model.GetComponent<Animator>();
            avatar.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>("Assets/Animations/Character.controller");
            var rig = model.AddComponent<AvatarRig>();
            var rigSettings = new SerializedObject(rig);
            rigSettings.FindProperty("motionEndpoint").stringValue = "ws://127.0.0.1:8791";
            rigSettings.ApplyModifiedPropertiesWithoutUndo();
            var nav = root.AddComponent<NavMeshAgent>();
            nav.radius = .26f;
            nav.enabled = false;
            var lab = root.AddComponent<LabController>();
            lab.body = rig;
            lab.player = playerRoot.transform;
            lab.red = red ? red.transform : null;
            lab.blue = blue ? blue.transform : null;
            lab.speech = root.AddComponent<AiWorld.VisualLab.OptionalSpeech>();
            lab.playerView = firstPerson;
            lab.playerController = controller;
            if (red) Obstacle(red, new Vector3(1.13f,1.1f,1.02f), Vector3.zero);
            if (blue) Obstacle(blue, new Vector3(1.13f,1.1f,1.02f), Vector3.zero);
            Obstacle(playerRoot, new Vector3(.85f,1.8f,.7f), Vector3.up * .9f);
            var eyes = new GameObject("RadDoll view").AddComponent<Camera>();
            eyes.enabled = false;
            eyes.fieldOfView = 63;
            eyes.aspect = 640f / 384f;
            eyes.cullingMask &= ~(1 << 8);
            lab.eyes = eyes;
            var observer = new GameObject("Observer").AddComponent<Camera>();
            observer.transform.position = new Vector3(7.15f, 9.75f, -8.5f);
            observer.transform.LookAt(new Vector3(0,0,.3f));
            observer.fieldOfView = 52;
            observer.enabled = false;
            lab.observer = observer;
            RenderSettings.ambientLight = new Color(.51f,.54f,.59f);
            var light = new GameObject("Sun").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.42f;
            light.transform.rotation = Quaternion.Euler(48, -34, 0);
            light.shadows = LightShadows.Soft;
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            Debug.Log("[VisualLab] scene ready, RadDoll Animator and VRM instance verified");
        }

        public static void BuildPlayer()
        {
            var args = System.Environment.GetCommandLineArgs();
            BuildScene();
            var index = System.Array.IndexOf(args, "-labBuild");
            var destination = index >= 0 && index + 1 < args.Length ? args[index + 1] : "Build/VisualLab.exe";
            var previous = PlayerSettings.insecureHttpOption;
            try
            {
                PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
                var result = BuildPipeline.BuildPlayer(new[] { ScenePath }, destination, BuildTarget.StandaloneWindows64, BuildOptions.None);
                if (result.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
                    throw new System.InvalidOperationException(result.summary.result.ToString());
            }
            finally
            {
                PlayerSettings.insecureHttpOption = previous;
            }
        }

        static GameObject LoadAvatar(string path, Transform parent)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!prefab) throw new System.InvalidOperationException("Avatar import failed: " + path);
            var model = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            var animator = model.GetComponent<Animator>();
            if (!animator || !animator.isHuman || !model.GetComponent<UniVRM10.Vrm10Instance>())
                throw new System.InvalidOperationException("Missing humanoid animator or VRM instance in " + path);
            return model;
        }

        static Material MaterialFor(string name, Color color)
        {
            var path = AssetDir + "/" + name + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material) return material;
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            material = new Material(shader) { color = color };
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        static void Obstacle(GameObject obj, Vector3 worldSize, Vector3 worldCentre)
        {
            var obstacle = obj.AddComponent<NavMeshObstacle>();
            obstacle.shape = NavMeshObstacleShape.Box;
            obstacle.size = Vector3.Scale(worldSize, new Vector3(1 / obj.transform.lossyScale.x, 1 / obj.transform.lossyScale.y, 1 / obj.transform.lossyScale.z));
            obstacle.center = obj.transform.InverseTransformVector(worldCentre);
            obstacle.carving = true;
            obstacle.carveOnlyStationary = false;
        }

        static GameObject Box(string name, Vector3 position, Vector3 scale, Color color, int layer)
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = name;
            box.layer = layer;
            box.transform.position = position;
            box.transform.localScale = scale;
            box.GetComponent<Renderer>().sharedMaterial = MaterialFor(name, color);
            return box;
        }
    }
}
