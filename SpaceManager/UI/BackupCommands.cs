using System.IO;
using System.Threading.Tasks;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal async Task<bool> BackupProfile(string file)
        {
            if(!Idle() || shuttingDown || closeAfter)return false;
            var snapshot=Data;
            var saved=await Run("备份本机数据",(token,progress)=>
            {
                token.ThrowIfCancellationRequested();
                new FilePolicy(snapshot,Db.DirectoryPath).Guard(Path.GetDirectoryName(file),true);
                Db.BackupTo(file,token,progress);
                return file;
            });
            if(saved==null)return false;
            if(!shuttingDown && !closeAfter)Toast("本机备份已保存并通过内容与完整性检查。");
            return true;
        }
    }
}
