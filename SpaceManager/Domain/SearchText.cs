using System;
using System.Text;

namespace SpaceManager
{
    // 仅用于名称查找。路径、卷、实体和归属身份仍以原始记录为准。
    internal static class SearchText
    {
        internal static string Key(string value)
        {
            if(string.IsNullOrEmpty(value))return "";
            try{return value.Normalize(NormalizationForm.FormC).ToUpperInvariant().Normalize(NormalizationForm.FormC);}
            catch(ArgumentException)
            {
                // .NET 不接受孤立的代理项。保留原字符，不让单个异常名称使整页失败。
                return value.ToUpperInvariant();
            }
        }

        internal static bool Contains(string value,string key)
        {
            if(string.IsNullOrEmpty(value))return key.Length==0;
            return IsBasicName(value)?value.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0:
                Key(value).IndexOf(key,StringComparison.Ordinal)>=0;
        }

        private static bool IsBasicName(string value)
        {
            foreach(char c in value)
                if(c>=128 && (c<'\u4e00' || c>'\u9fff'))return false;
            return true;
        }

        // SQLite LIKE 可自行处理 ASCII 大小写。常见名称仅需空标记，有组合字符或
        // 非 ASCII 大小写变化的名称才另存查询键。NULL 保留给旧程序写入的行。
        internal static string Alias(string value)
        {
            if(string.IsNullOrEmpty(value) || IsBasicName(value))return "";
            string key=Key(value);
            if(key.Length!=value.Length)return key;
            for(int j=0;j<key.Length;j++)
            {
                char original=value[j];
                if(original is >= 'a' and <= 'z')original=(char)(original-'a'+'A');
                if(original!=key[j])return key;
            }
            return "";
        }

        internal static string Pattern(string key)=>"%"+key.Replace(@"\",@"\\").Replace("%",@"\%").Replace("_",@"\_")+"%";
    }
}
