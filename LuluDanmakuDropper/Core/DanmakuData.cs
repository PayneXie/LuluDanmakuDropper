using System;

namespace LuluDanmakuDropper.Core
{
    public enum DanmakuType
    {
        Gift,
        SuperChat,
        Guard, // 舰长
        Danmu
    }

    public class DanmakuData
    {
        public DanmakuType Type { get; set; }
        
        // 通用字段
        public string UserName { get; set; }
        public string UserFace { get; set; } // 头像URL
        public string Content { get; set; } // 弹幕内容 或 礼物名称
        
        // 礼物/SC 专属
        public string GiftName { get; set; }
        public int GiftCount { get; set; }
        public string GiftImgUrl { get; set; } // 礼物图片URL
        public decimal Price { get; set; } // 价值 (RMB)
        public bool IsPaid { get; set; } // 是否为付费
        
        // 原始数据
        public string RawJson { get; set; }
    }
}