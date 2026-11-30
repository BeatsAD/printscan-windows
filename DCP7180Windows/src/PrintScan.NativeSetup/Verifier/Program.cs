using PrintScan.Setup;

if (args.Length != 1) return 1;
try
{
    InstallFiles.VerifyExisting(AppContext.BaseDirectory, args[0]);
    Console.WriteLine("安装文件与自带运行环境校验通过。");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("安装校验失败：" + ex.Message);
    return 2;
}
