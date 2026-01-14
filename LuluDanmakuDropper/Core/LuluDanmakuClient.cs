using System;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SocketIOClient;

namespace LuluDanmakuDropper.Core
{
    public class LuluDanmakuClient
    {
        private SocketIOClient.SocketIO _client;
        private readonly string _serverUrl;

        // 事件：当收到有效弹幕数据时触发
        public event Action<DanmakuData> OnDanmakuReceived;
        public event Action OnConnected;
        public event Action<string> OnError;
        public event Action<string> OnDisconnected;

        public bool IsConnected => _client?.Connected ?? false;

        public LuluDanmakuClient(string serverUrl = "http://localhost:18888")
        {
            _serverUrl = serverUrl;
            InitializeClient();
        }

        private void InitializeClient()
        {
            _client = new SocketIOClient.SocketIO(_serverUrl);

            _client.OnConnected += (sender, e) => OnConnected?.Invoke();
            _client.OnDisconnected += (sender, e) => OnDisconnected?.Invoke(e);
            _client.OnError += (sender, e) => OnError?.Invoke(e);

            // 监听 "danmu-message" 事件
            _client.On("danmu-message", response =>
            {
                try
                {
                    // 终极方案：直接获取 raw message 或者用最宽泛的类型
                    // 既然之前报错 "The JSON value could not be converted to System.String"
                    // 说明它是一个 Object 或 Array，不能直接转 String
                    
                    string jsonStr = response.ToString(); // 获取最原始的 Socket.IO 消息体字符串

                    // 如果 response.ToString() 返回的是类似 [ { "cmd":... } ] 的结构
                    // 我们需要提取里面的内容
                    if (jsonStr.Trim().StartsWith("["))
                    {
                        try 
                        {
                            var jArray = JArray.Parse(jsonStr);
                            if (jArray.Count > 0)
                            {
                                jsonStr = jArray[0].ToString();
                            }
                        }
                        catch { /* 忽略解析错误，继续尝试直接用 */ }
                    }

                    if (!string.IsNullOrEmpty(jsonStr))
                    {
                        ParseMessage(jsonStr);
                    }
                }
                catch (Exception ex)
                {
                    OnError?.Invoke($"Parse Error: {ex.Message}");
                }
            });
        }

        public async Task ConnectAsync()
        {
            if (_client == null) InitializeClient();
            try {
                await _client.ConnectAsync();
            } catch (Exception ex) {
                OnError?.Invoke($"Connect Failed: {ex.Message}");
            }
        }

        public async Task DisconnectAsync()
        {
            if (_client != null)
            {
                await _client.DisconnectAsync();
            }
        }

        private void ParseMessage(string json)
        {
            JObject jobj;
            try {
                jobj = JObject.Parse(json);
            } catch { return; }

            string cmd = jobj["cmd"]?.ToString();
            if (string.IsNullOrEmpty(cmd)) return;

            DanmakuData data = null;

            switch (cmd)
            {
                case "SEND_GIFT":
                case "COMBO_SEND":
                    data = ParseGift(jobj, json);
                    break;
                case "SUPER_CHAT_MESSAGE":
                    data = ParseSuperChat(jobj, json);
                    break;
                case "USER_TOAST_MSG": // 上舰
                    data = ParseGuard(jobj, json);
                    break;
                case "DANMU_MSG":
                    // 如果需要普通弹幕掉落，可以在这里处理
                    break;
            }

            if (data != null)
            {
                OnDanmakuReceived?.Invoke(data);
            }
        }

        private DanmakuData ParseGift(JObject root, string rawJson)
        {
            var data = root["data"];
            if (data == null) return null;

            string coinType = data["coin_type"]?.ToString();
            bool isGold = coinType == "gold";
            
            decimal totalCoin = 0;
            if (decimal.TryParse(data["total_coin"]?.ToString(), out decimal tc))
            {
                totalCoin = tc;
            }

            var result = new DanmakuData
            {
                Type = DanmakuType.Gift,
                UserName = data["uname"]?.ToString(),
                UserFace = data["face"]?.ToString(),
                GiftName = data["giftName"]?.ToString(),
                GiftCount = data["num"]?.ToObject<int>() ?? 1,
                Price = totalCoin / 1000m, // 金瓜子转RMB
                IsPaid = isGold,
                RawJson = rawJson
            };
            
            // 尝试获取礼物图片
            var giftInfo = data["gift_info"];
            if (giftInfo != null)
            {
                result.GiftImgUrl = giftInfo["webp"]?.ToString() ?? giftInfo["img_basic"]?.ToString();
            }
            
            return result;
        }

        private DanmakuData ParseSuperChat(JObject root, string rawJson)
        {
            var data = root["data"];
            if (data == null) return null;

            var userInfo = data["user_info"];
            
            return new DanmakuData
            {
                Type = DanmakuType.SuperChat,
                UserName = userInfo?["uname"]?.ToString(),
                UserFace = userInfo?["face"]?.ToString(),
                Content = data["message"]?.ToString(),
                Price = data["price"]?.ToObject<decimal>() ?? 0,
                IsPaid = true,
                RawJson = rawJson
            };
        }

        private DanmakuData ParseGuard(JObject root, string rawJson)
        {
            var data = root["data"];
            if (data == null) return null;

            decimal price = data["price"]?.ToObject<decimal>() ?? 0;

            return new DanmakuData
            {
                Type = DanmakuType.Guard,
                UserName = data["username"]?.ToString(),
                UserFace = data["face"]?.ToString(),
                GiftName = "大航海", 
                Price = price / 1000m,
                IsPaid = true,
                RawJson = rawJson
            };
        }
    }
}