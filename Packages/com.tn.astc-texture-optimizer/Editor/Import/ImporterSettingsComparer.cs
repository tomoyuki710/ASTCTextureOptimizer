using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using Object = UnityEngine.Object;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 2 つの TextureImporter のシリアライズ済み設定を比較し、差分のあるプロパティパスを列挙する。
    /// 公開 API で複製した設定の等価性検証に使う（仕様第5.2節）。GUID は Importer 本体には含まれない。
    /// </summary>
    public static class ImporterSettingsComparer
    {
        public static List<string> FindDifferences(TextureImporter expected, TextureImporter actual, IReadOnlyCollection<string> ignoredPathPrefixes)
        {
            Dictionary<string, string> expectedValues = Collect(expected);
            Dictionary<string, string> actualValues = Collect(actual);
            SortedSet<string> paths = new SortedSet<string>(StringComparer.Ordinal);
            paths.UnionWith(expectedValues.Keys);
            paths.UnionWith(actualValues.Keys);

            List<string> differences = new List<string>();
            foreach (string path in paths)
            {
                if (IsIgnored(path, ignoredPathPrefixes))
                {
                    continue;
                }

                expectedValues.TryGetValue(path, out string expectedValue);
                actualValues.TryGetValue(path, out string actualValue);
                if (!string.Equals(expectedValue, actualValue, StringComparison.Ordinal))
                {
                    string none = Loc.T("(なし)", "(none)");
                    differences.Add($"{path}: '{expectedValue ?? none}' -> '{actualValue ?? none}'");
                }
            }

            return differences;
        }

        private static bool IsIgnored(string path, IReadOnlyCollection<string> ignoredPathPrefixes)
        {
            if (ignoredPathPrefixes == null)
            {
                return false;
            }

            foreach (string prefix in ignoredPathPrefixes)
            {
                if (path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>シリアライズ済み設定のプロパティパスと値（キャッシュの入力指紋にも使う）。</summary>
        public static Dictionary<string, string> Collect(TextureImporter importer)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
            using (SerializedObject serializedObject = new SerializedObject(importer))
            {
                SerializedProperty iterator = serializedObject.GetIterator();
                bool enterChildren = true;
                while (iterator.Next(enterChildren))
                {
                    enterChildren = true;
                    string value = ToValueString(iterator);
                    if (value != null)
                    {
                        values[iterator.propertyPath] = value;
                    }
                }
            }

            return values;
        }

        private static string ToValueString(SerializedProperty property)
        {
            switch (property.propertyType)
            {
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask:
                case SerializedPropertyType.Character:
                case SerializedPropertyType.ArraySize:
                    return property.longValue.ToString(CultureInfo.InvariantCulture);
                case SerializedPropertyType.Boolean:
                    return property.boolValue ? "true" : "false";
                case SerializedPropertyType.Float:
                    return property.doubleValue.ToString("R", CultureInfo.InvariantCulture);
                case SerializedPropertyType.String:
                    return property.stringValue;
                case SerializedPropertyType.Enum:
                    return property.intValue.ToString(CultureInfo.InvariantCulture);
                case SerializedPropertyType.ObjectReference:
                    // instance ID は Editor の再起動で変わるため、参照先の GUID で表す。
                    Object reference = property.objectReferenceValue;
                    return reference != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(reference)) : "null";
                default:
                    return null;
            }
        }
    }
}
