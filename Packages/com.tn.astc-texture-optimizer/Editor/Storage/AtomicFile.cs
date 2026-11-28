using System;
using System.IO;
using System.Text;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 同じフォルダの一時ファイルに書いてから置き換える書き込み（仕様第10.5節: 部分書き込みによる破損を防ぐ）。
    /// 途中で止まっても既存のファイルは壊れない。
    /// </summary>
    public static class AtomicFile
    {
        private const string TemporaryExtension = ".tmp";

        public static readonly Encoding Utf8WithoutBom = new UTF8Encoding(false);

        public static void WriteAllText(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + TemporaryExtension;
            try
            {
                File.WriteAllText(temporaryPath, text, Utf8WithoutBom);
                if (File.Exists(path))
                {
                    File.Replace(temporaryPath, path, null);
                }
                else
                {
                    File.Move(temporaryPath, path);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
    }
}
