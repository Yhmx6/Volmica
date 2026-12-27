using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace SpaceManager
{
    // 只用于空间快照和单卷恢复记录。保留旧 JSON 的属性名及整数精度，不改变设置、偏好或其他协议。
    internal static class SnapshotJson
    {
        private static readonly Encoding Utf8=new UTF8Encoding(false,true);
        private static DataContractJsonSerializer Codec(Type type)=>new DataContractJsonSerializer(type,
            new DataContractJsonSerializerSettings{MaxItemsInObjectGraph=int.MaxValue});

        internal static string Write(Snapshot data)=>Encode(data);
        internal static string Write(Volume disk)=>Encode(disk);
        private static string Encode<T>(T value)
        {
            using var stream=new MemoryStream();
            Codec(typeof(T)).WriteObject(stream,value);
            return Utf8.GetString(stream.GetBuffer(),0,checked((int)stream.Length));
        }

        internal static Snapshot Read(string json)
        {
            // 小快照采用原读法，避免第一次打开时的契约初始化成本。
            if(json.Length<128*1024)return Info.Read<Snapshot>(json);
            try
            {
                var quotas=new XmlDictionaryReaderQuotas();
                XmlDictionaryReaderQuotas.Max.CopyTo(quotas);
                quotas.MaxDepth=64;
                using var reader=JsonReaderWriterFactory.CreateJsonReader(Utf8.GetBytes(json),quotas);
                var snapshot=(Snapshot)Codec(typeof(Snapshot)).ReadObject(reader);
                if(reader.Read())throw new SerializationException("快照存在多余数据。");
                return snapshot;
            }
            catch(Exception e) when(e is SerializationException or XmlException or ArgumentException or FormatException or OverflowException)
            {
                // 历史 JSON 交回原解码器，结果仍须经过 Store 对路径、记录和重复身份的校验。
                return Info.Read<Snapshot>(json);
            }
        }
    }
}
