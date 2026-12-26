// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YMusic.Core.Engine
{
    public enum EngineErrorKind { Network, Parse, Oom, Technical, Other }

    /// <summary>The one error object that crosses every tier: a category or a site code, minted once.</summary>
    public sealed class WireError
    {
        public string Code;
        public string Message;
        public string Name;
        public string UserMessage;
        public string Stack;

        public WireError(string code, string message)
        {
            Code = code;
            Message = message;
        }

        public string ToReason()
        {
            var json = new JObject { ["code"] = Code };
            if (Message != null) json["message"] = Message;
            if (Name != null) json["name"] = Name;
            if (UserMessage != null) json["userMessage"] = UserMessage;
            if (Stack != null) json["stack"] = Stack;
            return json.ToString(Formatting.None);
        }
    }

    public sealed class EngineException : Exception
    {
        public string Code { get; }
        public EngineErrorKind Kind { get; }
        public string UserMessage { get; }
        public string JsStack { get; }

        public EngineException(WireError wire) : base(wire.Code + ": " + (wire.Message ?? ""))
        {
            Code = wire.Code;
            UserMessage = wire.UserMessage;
            JsStack = wire.Stack;
            switch (wire.Code)
            {
                case "network": Kind = EngineErrorKind.Network; break;
                case "parse": Kind = EngineErrorKind.Parse; break;
                case "oom": Kind = EngineErrorKind.Oom; break;
                default: Kind = IsSiteCode(wire.Code) ? EngineErrorKind.Technical : EngineErrorKind.Other; break;
            }
        }

        public static EngineException Site(string code, string message)
        {
            return new EngineException(new WireError(code, message));
        }

        public static EngineException DecodeReset(string reason)
        {
            try
            {
                var json = JObject.Parse(reason);
                var code = (string)json["code"];
                if (!string.IsNullOrEmpty(code))
                {
                    return new EngineException(new WireError(code, (string)json["message"])
                    {
                        Name = (string)json["name"],
                        UserMessage = (string)json["userMessage"],
                        Stack = (string)json["stack"],
                    });
                }
            }
            catch (JsonException) { }
            return Site(FindSiteCode(reason) ?? "W20005", reason);
        }

        public static bool IsSiteCode(string code)
        {
            if (code == null || code.Length != 6) return false;
            if (code[0] != 'E' && code[0] != 'R' && code[0] != 'W') return false;
            for (int i = 1; i < 6; i++)
            {
                if (code[i] < '0' || code[i] > '9') return false;
            }
            return true;
        }

        public static string FindSiteCode(string text)
        {
            if (text == null) return null;
            for (int start = 0; start + 6 <= text.Length; start++)
            {
                bool before = start == 0 || !IsAsciiAlnum(text[start - 1]);
                bool after = start + 6 == text.Length || !IsAsciiAlnum(text[start + 6]);
                if (before && after && IsSiteCode(text.Substring(start, 6))) return text.Substring(start, 6);
            }
            return null;
        }

        private static bool IsAsciiAlnum(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }
    }
}
