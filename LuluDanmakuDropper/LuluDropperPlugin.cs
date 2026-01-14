using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using LuluDanmakuDropper.Core;
using UnityEngine;
using UnityEngine.Networking;
using Random = UnityEngine.Random;

namespace LuluDanmakuDropper
{
    [BepInPlugin("com.hanshu.luludropper", "Lulu Danmaku Dropper", "2.4.0")]
    public class LuluDropperPlugin : BaseUnityPlugin
    {
        private LuluDanmakuClient _client;
        
        // 配置项
        private bool _isGuiOpen = false;
        private bool _isDropEmote = true;
        private bool _isDropThumbnail = true;
        private bool _isPaidOnly = false;
        
        // 物理配置
        private float _dropHeight = 10f;
        private float _dropScale = 1.5f;
        
        // 手动校准配置
        private float _headOffsetY = 0f;
        private float _headWidthScale = 1.0f;
        
        private Rect _windowRect = new Rect(20, 20, 300, 450);
        private Dictionary<string, Sprite> _spriteCache = new Dictionary<string, Sprite>();
        private readonly ConcurrentQueue<Action> _mainThreadQueue = new ConcurrentQueue<Action>();
        private static readonly List<Collider> _currentItemColliders = new List<Collider>();
        private GameObject _cachedModel;
        
        private GameObject _colliderHolder;
        private Vector3 _currentHeadPos; 
        private Vector3 _headVelocity;

        private void Awake()
        {
            Logger.LogInfo("Lulu Dropper 2.4: 初始化...");
            InitializeClient();
        }

        private void Start()
        {
            _client.ConnectAsync();
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.Delete) || Input.GetKeyDown(KeyCode.F10))
            {
                _isGuiOpen = !_isGuiOpen;
            }
            
            EnsureModelHasCollider();
            
            while (_mainThreadQueue.TryDequeue(out var action))
            {
                try { action?.Invoke(); }
                catch (Exception ex) { Logger.LogError($"回调执行错误: {ex}"); }
            }
        }
        
        private void EnsureModelHasCollider()
        {
            if (_cachedModel == null || !_cachedModel.activeInHierarchy)
            {
                foreach (var go in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects())
                {
                    if (go.activeInHierarchy && (go.name.Contains("Model") || go.name.Contains("Live2D")))
                    {
                        _cachedModel = go;
                        Logger.LogInfo($"找到模型: {go.name}");
                        break;
                    }
                }
            }

            if (_cachedModel != null)
            {
                var oldHolders = GameObject.FindObjectsOfType<GameObject>();
                foreach (var obj in oldHolders)
                {
                    if (obj.name == "LuluHeadCollider" && obj != _colliderHolder)
                    {
                        Destroy(obj);
                    }
                }

                float maxY = float.MinValue;
                float minX = float.MaxValue, maxX = float.MinValue;
                bool foundAny = false;

                foreach (var r in _cachedModel.GetComponentsInChildren<Renderer>())
                {
                    if (!r.enabled || r.bounds.size.magnitude < 0.01f) continue;
                    if (r.bounds.max.y > maxY) maxY = r.bounds.max.y;
                    if (r.bounds.min.x < minX) minX = r.bounds.min.x;
                    if (r.bounds.max.x > maxX) maxX = r.bounds.max.x;
                    foundAny = true;
                }
                
                if (foundAny)
                {
                    if (_colliderHolder == null)
                    {
                        _colliderHolder = new GameObject("LuluHeadCollider");
                        _colliderHolder.layer = 8; 
                        
                        var cap = _colliderHolder.AddComponent<CapsuleCollider>();
                        cap.direction = 0; 
                        
                        var mat = new PhysicsMaterial();
                        mat.dynamicFriction = 0.0f;
                        mat.staticFriction = 0.0f;
                        mat.bounciness = 0.0f; 
                        // mat.bounceCombine = PhysicsMaterialCombine.Minimum;
                        cap.material = mat;

                        _colliderHolder.AddComponent<BoxColliderVisualizer>();
                        DontDestroyOnLoad(_colliderHolder);
                    }

                    float modelWidth = maxX - minX;
                    float width = modelWidth * _headWidthScale * 1.5f; 
                    if (width < 0.5f) width = 0.5f;
                    if (width > 15.0f) width = 15.0f;

                    float topY = maxY;
                    float height = 0.5f; 
                    float centerX = (minX + maxX) / 2;
                    
                    float finalY = topY - (height / 2) + _headOffsetY;

                    Vector3 targetPos = new Vector3(centerX, finalY, 20f);
                    
                    _colliderHolder.transform.position = Vector3.SmoothDamp(_colliderHolder.transform.position, targetPos, ref _headVelocity, 0.1f);
                    _colliderHolder.transform.rotation = Quaternion.identity;

                    var col = _colliderHolder.GetComponent<CapsuleCollider>();
                    col.center = Vector3.zero;
                    col.height = width; 
                    col.radius = height / 2;
                }
            }
        }

        private void InitializeClient()
        {
            _client = new LuluDanmakuClient("http://localhost:18888");
            _client.OnConnected += () => Logger.LogInfo("已连接到弹幕机!");
            _client.OnDanmakuReceived += (data) =>
            {
                if (_isPaidOnly && !data.IsPaid) return;
                string url = null;
                if (_isDropThumbnail && !string.IsNullOrEmpty(data.UserFace)) url = data.UserFace;
                else if (_isDropEmote && !string.IsNullOrEmpty(data.GiftImgUrl)) url = data.GiftImgUrl;

                if (!string.IsNullOrEmpty(url))
                {
                    if (url.StartsWith("http://")) url = url.Replace("http://", "https://");
                    _mainThreadQueue.Enqueue(() => StartCoroutine(ProcessDrop(url)));
                }
            };
        }

        private IEnumerator ProcessDrop(string url)
        {
            Sprite sprite = null;
            if (_spriteCache.ContainsKey(url))
            {
                sprite = _spriteCache[url];
            }
            else
            {
                using (UnityWebRequest www = UnityWebRequestTexture.GetTexture(url))
                {
                    yield return www.SendWebRequest();
                    if (!www.isNetworkError && !www.isHttpError)
                    {
                        Texture2D texture = DownloadHandlerTexture.GetContent(www);
                        if (texture != null)
                        {
                            Texture2D circleTex = CropToCircle(texture);
                            sprite = Sprite.Create(circleTex, new Rect(0, 0, circleTex.width, circleTex.height), new Vector2(0.5f, 0.5f));
                            _spriteCache[url] = sprite;
                        }
                    }
                }
            }

            if (sprite != null) SpawnObject(sprite);
        }

        private Texture2D CropToCircle(Texture2D original)
        {
            int w = original.width;
            int h = original.height;
            int r = Mathf.Min(w, h) / 2;
            int centerX = w / 2;
            int centerY = h / 2;
            int rSquared = r * r;

            Texture2D circle = new Texture2D(w, h, TextureFormat.ARGB32, false);
            Color[] pixels = original.GetPixels();
            Color[] newPixels = new Color[pixels.Length];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int dx = x - centerX;
                    int dy = y - centerY;
                    if (dx * dx + dy * dy <= rSquared)
                    {
                        newPixels[y * w + x] = pixels[y * w + x];
                    }
                    else
                    {
                        newPixels[y * w + x] = Color.clear;
                    }
                }
            }
            
            circle.SetPixels(newPixels);
            circle.Apply();
            return circle;
        }

        private void SpawnObject(Sprite sprite)
        {
            Vector3 spawnPos;
            Vector3 targetPos;
            Camera cam = Camera.main;

            if (_colliderHolder != null)
            {
                float colliderWidth = 2.0f; 
                var capCol = _colliderHolder.GetComponent<CapsuleCollider>();
                if (capCol != null) colliderWidth = capCol.height;
                else
                {
                    var boxCol = _colliderHolder.GetComponent<BoxCollider>();
                    if (boxCol != null) colliderWidth = boxCol.size.x;
                }

                float spawnRange = (colliderWidth * 0.8f) / 2;
                float randomX = Random.Range(-spawnRange, spawnRange);
                
                spawnPos = _colliderHolder.transform.position + new Vector3(randomX, 40f, 0);
                targetPos = _colliderHolder.transform.position; 
            }
            else if (cam != null)
            {
                spawnPos = cam.ViewportToWorldPoint(new Vector3(Random.Range(0.2f, 0.8f), 3.0f, 20f));
                targetPos = cam.ViewportToWorldPoint(new Vector3(0.5f, 0.5f, 20f));
            }
            else
            {
                spawnPos = new Vector3(Random.Range(-5f, 5f), 40f, 20f);
                targetPos = Vector3.zero;
            }

            GameObject go = new GameObject("LuluDropItem");
            go.transform.position = spawnPos;
            go.transform.localScale = new Vector3(_dropScale, _dropScale, 1f); 
            go.layer = 8; 

            var renderer = go.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.sortingOrder = 2000; 

            var rb = go.AddComponent<Rigidbody>();
            rb.mass = 10f; 
            rb.drag = 0f; 
            rb.angularDrag = 0.5f; 
            rb.useGravity = false; 
            rb.constraints = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationY;
            rb.collisionDetectionMode = CollisionDetectionMode.Continuous;

            go.AddComponent<CustomGravity>().GravityScale = 10f;
            
            var direction = (targetPos - spawnPos).normalized;
            direction.x += Random.Range(-0.2f, 0.2f);
            
            Vector3 initialVelocity = direction * 5f; 
            initialVelocity.y = -20f; 
            rb.velocity = initialVelocity;
            
            rb.AddTorque(0, 0, Random.Range(-10f, 10f));

            var scatter = go.AddComponent<ScatterOnCollision>();
            scatter.TargetColliderName = "LuluHeadCollider"; 
            scatter.PushForce = 10f; 

            var col = go.AddComponent<SphereCollider>();
            col.radius = 0.5f; 
            
            var matItem = new PhysicsMaterial();
            matItem.bounciness = 0.0f; 
            matItem.dynamicFriction = 0.0f;
            matItem.staticFriction = 0.0f;
            // matItem.bounceCombine = PhysicsMaterialCombine.Minimum;
            col.material = matItem;

            foreach (var otherCol in _currentItemColliders)
            {
                if (otherCol != null) Physics.IgnoreCollision(col, otherCol);
            }
            _currentItemColliders.RemoveAll(c => c == null);
            _currentItemColliders.Add(col);
            
            Destroy(go, 10f);
        }

        private void OnGUI()
        {
            if (_isGuiOpen)
            {
                _windowRect = GUI.Window(10086, _windowRect, WindowFunc, "Lulu Dropper 2.4 (Hit Reaction)");
            }
        }

        private void WindowFunc(int id)
        {
            GUILayout.BeginVertical();
            GUILayout.Label($"Status: {(_client.IsConnected ? "Connected" : "Disconnected")}");
            _isPaidOnly = GUILayout.Toggle(_isPaidOnly, "仅付费 (Paid Only)");
            _isDropThumbnail = GUILayout.Toggle(_isDropThumbnail, "掉落头像");
            _isDropEmote = GUILayout.Toggle(_isDropEmote, "掉落礼物");
            
            GUILayout.Space(10);
            GUILayout.Label("=== 掉落设置 ===");
            GUILayout.Label($"掉落高度: {_dropHeight:F1}");
            _dropHeight = GUILayout.HorizontalSlider(_dropHeight, 0f, 20f);
            GUILayout.Label($"物品缩放: {_dropScale:F2}");
            _dropScale = GUILayout.HorizontalSlider(_dropScale, 1f, 10f);

            GUILayout.Space(10);
            GUILayout.Label("=== 头部碰撞校准 ===");
            GUILayout.Label($"垂直偏移 (Y Offset): {_headOffsetY:F2}");
            _headOffsetY = GUILayout.HorizontalSlider(_headOffsetY, -5f, 5f);
            
            GUILayout.Label($"宽度调整 (Width): {_headWidthScale:F2}");
            _headWidthScale = GUILayout.HorizontalSlider(_headWidthScale, 0.5f, 5.0f);

            GUILayout.Space(10);
            if (GUILayout.Button("Test Drop (测试掉落)"))
            {
                StartCoroutine(ProcessDrop("https://i0.hdslb.com/bfs/face/member/noface.jpg"));
            }
            GUILayout.EndVertical();
            GUI.DragWindow();
        }
    }

    // 碰撞散开脚本
    public class ScatterOnCollision : MonoBehaviour
    {
        public string TargetColliderName = "LuluHeadCollider";
        public float PushForce = 10f;
        
        private bool _hasCollided = false;
        private Rigidbody _rb;
        private Collider _myCollider;

        void Start()
        {
            _rb = GetComponent<Rigidbody>();
            _myCollider = GetComponent<Collider>();
        }

        void OnCollisionEnter(Collision collision)
        {
            if (_hasCollided) return;

            if (collision.gameObject.name == TargetColliderName)
            {
                _hasCollided = true;
                
                float relativeX = transform.position.x - collision.transform.position.x;
                
                float directionX = relativeX > 0 ? 1f : -1f;
                if (Mathf.Abs(relativeX) < 0.1f) directionX = Random.Range(0, 2) == 0 ? 1f : -1f;
                
                Vector3 currentVel = _rb.velocity;
                
                float horizontalSpeed = 20f * directionX;
                
                float verticalSpeed = currentVel.y;
                if (verticalSpeed > 0) verticalSpeed = -5f; 
                if (verticalSpeed > -10f) verticalSpeed = -10f;

                _rb.velocity = new Vector3(horizontalSpeed, verticalSpeed, 0);
                
                Physics.IgnoreCollision(_myCollider, collision.collider);
                
                // 触发受击反馈
                ModelManipulator.TriggerHitReaction();
            }
        }
    }

    // 模型参数操纵器 (反射版，不依赖 Harmony)
    public static class ModelManipulator
    {
        private static Type _requestType;
        private static object _executorInstance;
        private static MethodInfo _applyMethod;
        private static bool _initialized = false;

        public static void Initialize()
        {
            if (_initialized) return;

            try 
            {
                Debug.Log("LuluDropper: 开始初始化 ModelManipulator...");

                // 手动查找 VTubeStudioAPI
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                Type apiType = null;
                foreach (var asm in assemblies)
                {
                    apiType = asm.GetType("VTubeStudioAPI");
                    if (apiType != null) 
                    {
                        Debug.Log($"LuluDropper: 找到 VTubeStudioAPI 在程序集: {asm.FullName}");
                        break;
                    }
                }
                
                if (apiType == null) 
                {
                    Debug.LogError("LuluDropper: 找不到 VTubeStudioAPI 类型!");
                    return;
                }
                
                var executorsField = apiType.GetField("executors", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (executorsField == null) 
                {
                    Debug.LogError("LuluDropper: 找不到 executors 字段!");
                    return;
                }
                
                var apiExecutors = executorsField.GetValue(null);
                if (apiExecutors == null) 
                {
                    Debug.LogError("LuluDropper: apiExecutors 为空!");
                    return;
                }

                // 获取 ExecutorInstance_InjectParameterDataRequest
                var execType = apiExecutors.GetType();
                // 注意：这里可能是 Field 而不是 Property，Sample 代码里是 apiExecutors.ExecutorInstance_InjectParameterDataRequest
                var executorField = execType.GetField("ExecutorInstance_InjectParameterDataRequest", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (executorField != null)
                {
                    _executorInstance = executorField.GetValue(apiExecutors);
                }
                else
                {
                    // 尝试 Property
                    var executorProp = execType.GetProperty("ExecutorInstance_InjectParameterDataRequest", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (executorProp != null) _executorInstance = executorProp.GetValue(apiExecutors, null);
                }

                if (_executorInstance == null) 
                {
                    Debug.LogError("LuluDropper: 找不到 ExecutorInstance_InjectParameterDataRequest!");
                    return;
                }

                // 获取 applyNewAPITrackingData
                _applyMethod = _executorInstance.GetType().GetMethod("applyNewAPITrackingData", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                
                if (_applyMethod == null)
                {
                    Debug.LogError("LuluDropper: 找不到 applyNewAPITrackingData 方法!");
                    return;
                }

                // 获取 APITrackingDataParamRequest
                _requestType = apiType.Assembly.GetType("APITrackingDataParamRequest");
                if (_requestType == null)
                {
                    Debug.LogError("LuluDropper: 找不到 APITrackingDataParamRequest 类型!");
                    return;
                }

                _initialized = true;
                Debug.Log("LuluDropper: ModelManipulator 初始化成功!");
            }
            catch (Exception ex)
            {
                Debug.LogError($"LuluDropper: ModelManipulator 初始化失败: {ex}");
            }
        }

        public static void TriggerHitReaction()
        {
            if (!_initialized) 
            {
                Initialize();
                if (!_initialized) return;
            }

            try 
            {
                var listType = typeof(List<>).MakeGenericType(_requestType);
                var list = Activator.CreateInstance(listType);
                var addMethod = listType.GetMethod("Add");

                // 参数调整：力度加大，时间缩短
                // 低头 (FaceAngleY): -20 (更低)
                // 闭眼: 0
                AddParam(list, addMethod, "FaceAngleX", 0f, 1.0f, 0.1f); 
                AddParam(list, addMethod, "FaceAngleY", -20f, 1.0f, 0.1f); 
                AddParam(list, addMethod, "FaceAngleZ", 10f, 1.0f, 0.1f); 

                AddParam(list, addMethod, "EyeOpenLeft", 0f, 1.0f, 0.1f);
                AddParam(list, addMethod, "EyeOpenRight", 0f, 1.0f, 0.1f);
                
                // 惊讶嘴型
                AddParam(list, addMethod, "MouthOpenY", 1.0f, 1.0f, 0.1f);

                _applyMethod.Invoke(_executorInstance, new object[] { list });
                // Debug.Log("LuluDropper: 已触发受击表情!");
            }
            catch (Exception ex)
            {
                Debug.LogError($"LuluDropper: 注入表情异常: {ex}");
            }
        }

        private static void AddParam(object list, MethodInfo addMethod, string id, float value, float weight, float time)
        {
            try
            {
                // 构造函数签名检查：
                // APITrackingDataParamRequest(string id, InjectParameterDataMode mode, string source, bool setOriginal, float value, float weight, float time)
                // InjectParameterDataMode 是个枚举，反射时可以用 int 代替
                // mode: 0=Set, 1=Add. Sample 用 Add(1)。
                
                // 注意：枚举类型在反射构造时可能需要精确匹配类型，或者传 int 也可以
                // 我们尝试获取 InjectParameterDataMode 枚举类型
                var modeType = _requestType.Assembly.GetType("InjectParameterDataMode");
                object modeValue = 1; // 默认为 int
                if (modeType != null)
                {
                    modeValue = Enum.ToObject(modeType, 1); // 转换为枚举
                }

                object req = Activator.CreateInstance(_requestType, new object[] { 
                    id, 
                    modeValue, // 传入枚举值而不是 int，防止类型不匹配
                    "LuluDropper", 
                    false, 
                    value, 
                    weight, 
                    time 
                });
                
                addMethod.Invoke(list, new object[] { req });
            }
            catch (Exception ex)
            {
                Debug.LogError($"LuluDropper: 构造请求失败 ({id}): {ex}");
            }
        }
    }

    public class CustomGravity : MonoBehaviour
    {
        public float GravityScale = 10.0f;
        private Rigidbody _rb;
        
        void Start()
        {
            _rb = GetComponent<Rigidbody>();
        }
        
        void FixedUpdate()
        {
            if (_rb)
            {
                _rb.AddForce(Physics.gravity * GravityScale * _rb.mass);
            }
        }
    }

    public class BoxColliderVisualizer : MonoBehaviour
    {
        private LineRenderer _lineRenderer;
        
        void Awake()
        {
            _lineRenderer = gameObject.AddComponent<LineRenderer>();
            _lineRenderer.positionCount = 5;
            _lineRenderer.loop = true;
            _lineRenderer.startWidth = 0.05f;
            _lineRenderer.endWidth = 0.05f;
            _lineRenderer.useWorldSpace = true;
            
            var shader = Shader.Find("Hidden/Internal-Colored") ?? Shader.Find("Particles/Standard Unlit");
            var mat = new Material(shader);
            mat.color = Color.green;
            mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            _lineRenderer.material = mat;
        }
        
        public void UpdateVisuals(Collider col)
        {
            UpdatePoints(col);
        }
        
        void UpdatePoints(Collider col)
        {
            if (col == null) return;
            
            Vector3 center = Vector3.zero;
            Vector3 size = Vector3.zero;

            if (col is BoxCollider box)
            {
                center = col.transform.position + box.center;
                size = box.size;
            }
            else if (col is CapsuleCollider cap)
            {
                center = col.transform.position + cap.center;
                size = new Vector3(cap.height, cap.radius * 2, cap.radius * 2);
            }
            
            float hx = size.x / 2;
            float hy = size.y / 2;
            float z = center.z - 5.0f;
            
            _lineRenderer.SetPosition(0, new Vector3(center.x - hx, center.y - hy, z));
            _lineRenderer.SetPosition(1, new Vector3(center.x - hx, center.y + hy, z));
            _lineRenderer.SetPosition(2, new Vector3(center.x + hx, center.y + hy, z));
            _lineRenderer.SetPosition(3, new Vector3(center.x + hx, center.y - hy, z));
            _lineRenderer.SetPosition(4, new Vector3(center.x - hx, center.y - hy, z));
        }
    }
}