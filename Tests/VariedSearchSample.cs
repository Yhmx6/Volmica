namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 与纯编号基准分开，交错扩展名、组合字符、目录和空汇总。仅向新建样本写入。
        private static void SeedVariedNames(IndexSql sql,int count,string sample)
        {
            sql.Db.CreateFunction<string,string>("test_alias",SearchText.Alias,isDeterministic:true);
            // 同样是长名称，一组含较长的填充字符，另一组用固定序列打散，验证硬上限。
            if(sample=="wide")sql.Db.CreateFunction<long,string>("test_wide",id=>
            {
                const string letters="abcdefghijklmnopqrstuvwxyz0123456789";
                var data=new char[144];
                uint state=unchecked((uint)id*2654435761u);
                for(int j=0;j<data.Length;j++)
                {
                    state^=state<<13;state^=state>>17;state^=state<<5;
                    data[j]=letters[(int)(state%letters.Length)];
                }
                return new string(data)+"-"+id.ToString(System.Globalization.CultureInfo.InvariantCulture)+".dat";
            },isDeterministic:true);
            string names=sample=="wide"?"test_wide(n)":sample=="limit"?
                "printf('%08X-%08X-%0128d.dat',seed,seed*71,n)":
                @"CASE WHEN folder=1 THEN printf('目录-%07d',n)
 WHEN seed%11=0 THEN printf('样本-%07d.png',n)
 WHEN seed%11=1 THEN printf('écran_%%-%07d.dat',n)
 WHEN seed%11=2 THEN printf('PROJECT-%07d.BIN',n)
 WHEN seed%11=3 THEN printf('IMG-%08X.jpg',seed)
 WHEN seed%11=4 THEN printf('🌱-%07d.项目',n)
 WHEN seed%11=5 THEN printf('%07d-测试.zip',n)
 WHEN seed%11=6 THEN printf('a-%08X.c',seed)
 WHEN seed%11=7 THEN printf('%08X-doc.txt',seed)
 WHEN seed%11=8 THEN printf('ÉCRAN_%%-%07d.txt',n)
 WHEN seed%11=9 THEN printf('T-%07d.xlsx',n)
 ELSE printf('V%08X-%04d',seed,n%10000) END";
            sql.Exec(@"WITH RECURSIVE seq(n) AS (VALUES(2) UNION ALL SELECT n+1 FROM seq WHERE n<=$0),
 meta AS (SELECT n,(n*2654435761)%2147483647 seed,CASE WHEN n%32=2 THEN 1 ELSE 0 END folder,
 4096*((n*311)%997) amount FROM seq),
 names AS (SELECT n,seed,folder,amount,"+names+@" title FROM meta)
 INSERT INTO entry(g,n,p,depth,name,k,folder,dir,bytes,logical,tag,bill,changed,flags,links,search_alias)
 SELECT 1,n,1,1,title,printf('%016X-%032X-%016X',1,n,3),folder,
 CASE WHEN folder=1 THEN 'X:\'||title END,CASE WHEN folder=0 THEN amount END,
 CASE WHEN folder=0 THEN amount END,1,1-folder,1,CASE WHEN folder=1 THEN 16 ELSE 32 END,1,test_alias(title) FROM names",count);
            sql.Exec(@"INSERT INTO roll(g,n,t,bytes,logical,files)
 SELECT 1,n,1,4096*((n*311)%997),4096*((n*311)%997),1 FROM entry WHERE g=1 AND n>1 AND folder=1 AND n%128<>2");
        }
    }
}
