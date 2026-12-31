using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpaceManager
{
    // 历史资料里既有公有字段（隐私空间、外观），也有属性（快照、任务）。
    // 继续沿用原大小写、整数枚举和缺省值，额外字段不参与构造，不解析任何输入指定的类型。
    internal static class JsonContract
    {
        private static readonly JsonSerializerOptions Local=new JsonSerializerOptions
        {
            IncludeFields=true,
            PropertyNameCaseInsensitive=true,
            AllowDuplicateProperties=false,
            MaxDepth=64,
            Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters={new LegacyDate(),new LegacyOffset()}
        };

        internal static string Write(object value)=>JsonSerializer.Serialize(value,Local);
        internal static T Read<T>(string json)
        {
            if(typeof(T)==typeof(Dictionary<string,object>) || typeof(T)==typeof(object) || typeof(T)==typeof(object[]))
            {
                var value=Parse(json,int.MaxValue,64);
                if(value==null)return default;
                return value is T typed?typed:throw new ArgumentException("本机 JSON 类型不匹配。");
            }
            try { return JsonSerializer.Deserialize<T>(json,Local); }
            catch(JsonException e){throw new ArgumentException("本机 JSON 记录格式异常。",e);}
        }

        // 外部清单和模型回复只允许无类型的 JSON 值。保持原字段校验所依赖的数组和数字类型，
        // 不把数字字符串转换成数字，也不把重复字段交给不同的消费者各自解释。
        internal static Dictionary<string,object> Object(string json,int maxChars,int depth)=>
            Parse(json,maxChars,depth) as Dictionary<string,object>;
        private static object Parse(string json,int maxChars,int depth)
        {
            if(json==null || json.Length>maxChars)throw new ArgumentException("JSON 内容长度异常。");
            try
            {
                using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=depth,AllowDuplicateProperties=false});
                return Unpack(doc.RootElement,depth);
            }
            catch(JsonException e){throw new ArgumentException("JSON 内容格式异常。",e);}
        }

        private static object Unpack(JsonElement element,int remaining)
        {
            if(remaining<1)throw new JsonException();
            switch(element.ValueKind)
            {
                case JsonValueKind.Object:
                    var fields=new Dictionary<string,object>(StringComparer.Ordinal);
                    foreach(var field in element.EnumerateObject())
                    {
                        if(field.Name=="__type")throw new JsonException();
                        fields.Add(field.Name,Unpack(field.Value,remaining-1));
                    }
                    return fields;
                case JsonValueKind.Array:
                    var values=new object[element.GetArrayLength()];
                    int i=0;
                    foreach(var value in element.EnumerateArray())values[i++]=Unpack(value,remaining-1);
                    return values;
                case JsonValueKind.String:
                    var s=element.GetString();
                    // 只有带两端转义斜杠的旧格式才当作日期，普通同名字符串不隐式转换。
                    if(LegacyDate.TryParse(s,out var utc))
                    {
                        var raw=element.GetRawText();
                        if(raw.StartsWith("\"\\/Date(",StringComparison.Ordinal) && raw.EndsWith(")\\/\"",StringComparison.Ordinal))
                            return utc;
                    }
                    return s;
                case JsonValueKind.Number:
                    if(element.TryGetInt32(out int small))return small;
                    if(element.TryGetInt64(out long integer))return integer;
                    if(element.TryGetDecimal(out decimal exact) && element.GetRawText().AsSpan().IndexOfAny('e','E')<0)return exact;
                    if(element.TryGetDouble(out double floating) && double.IsFinite(floating))return floating;
                    throw new JsonException();
                case JsonValueKind.True:return true;
                case JsonValueKind.False:return false;
                case JsonValueKind.Null:return null;
                default:throw new JsonException();
            }
        }

        private sealed class LegacyDate : JsonConverter<DateTime>
        {
            public override DateTime Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
            {
                if(reader.TokenType!=JsonTokenType.String)throw new JsonException();
                if(TryParse(reader.GetString(),out var utc))return utc;
                if(reader.TryGetDateTime(out var iso))return iso;
                throw new JsonException();
            }
            internal static bool TryParse(string s,out DateTime utc)
            {
                utc=default;
                if(s.StartsWith("/Date(",StringComparison.Ordinal) && s.EndsWith(")/",StringComparison.Ordinal) && s.Length>8)
                {
                    var n=s.AsSpan(6,s.Length-8);
                    int zone=n.Slice(1).IndexOfAny('+','-');
                    if(zone>=0 && n.Length-zone==6 && n.Slice(zone+2).IndexOfAnyExceptInRange('0','9')<0)n=n.Slice(0,zone+1);
                    else if(n.Length>1 && char.IsAsciiLetter(n[n.Length-1]))n=n.Slice(0,n.Length-1);
                    if(long.TryParse(n,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long ms) &&
                        ms>=-62135596800000L && ms<=253402300799999L)
                    {
                        utc=DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
                        return true;
                    }
                }
                return false;
            }
            public override void Write(Utf8JsonWriter writer,DateTime value,JsonSerializerOptions options)
            {
                long ms=(value.ToUniversalTime().Ticks-DateTime.UnixEpoch.Ticks)/TimeSpan.TicksPerMillisecond;
                writer.WriteRawValue("\"\\/Date("+ms.ToString(CultureInfo.InvariantCulture)+")\\/\"",skipInputValidation:true);
            }
        }

        private sealed class LegacyOffset : JsonConverter<DateTimeOffset>
        {
            public override DateTimeOffset Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
            {
                if(reader.TokenType!=JsonTokenType.String)throw new JsonException();
                if(LegacyDate.TryParse(reader.GetString(),out var utc))return new DateTimeOffset(utc);
                if(reader.TryGetDateTimeOffset(out var iso))return iso;
                throw new JsonException();
            }
            public override void Write(Utf8JsonWriter writer,DateTimeOffset value,JsonSerializerOptions options)=>
                JsonSerializer.Serialize(writer,value.UtcDateTime,options);
        }

        // 回收对象标识以原匿名对象 JSON 的 UTF-8 字节绑定。这里必须连转义方式都保持一致。
        private static readonly JsonSerializerOptions Binding=new JsonSerializerOptions(Local)
        {
            Converters={new LegacyText()}
        };
        internal static string RecoveryBinding(object value)=>JsonSerializer.Serialize(value,Binding);
        private sealed class LegacyText : JsonConverter<string>
        {
            public override string Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>reader.GetString();
            public override void Write(Utf8JsonWriter writer,string value,JsonSerializerOptions options)=>
                writer.WriteRawValue(System.Web.HttpUtility.JavaScriptStringEncode(value,true),skipInputValidation:true);
        }
    }
}
