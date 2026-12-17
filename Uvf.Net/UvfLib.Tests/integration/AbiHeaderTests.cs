using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master.Exports;

namespace UvfLib.Tests.integration
{
    /// <summary>Bindings/include/titan_vault.h and the exports of the library declare the same functions and constants.</summary>
    [TestClass]
    public class AbiHeaderTests
    {
        private static readonly Regex Function = new(
            @"^\s*(?:[A-Za-z_][\w\s\*]*?[\s\*])(titan_vault_\w+)\s*\(([^;]*?)\)\s*;", RegexOptions.Multiline | RegexOptions.Singleline);

        private static readonly Regex Constant = new(@"^#define\s+(TITAN_VAULT_\w+)\s+(-?(?:0x)?[0-9A-Fa-f]+)", RegexOptions.Multiline);

        [TestMethod]
        public void Header_DeclaresEveryExportWithItsParameterCount()
        {
            Dictionary<string, int> declared = Function.Matches(StripComments(ReadHeader()))
                .ToDictionary(match => match.Groups[1].Value, match => CountParameters(match.Groups[2].Value));
            Dictionary<string, int> exported = typeof(TitanVaultExports).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Select(method => (Method: method, Attribute: method.GetCustomAttribute<UnmanagedCallersOnlyAttribute>()))
                .Where(pair => pair.Attribute?.EntryPoint is not null)
                .ToDictionary(pair => pair.Attribute!.EntryPoint!, pair => pair.Method.GetParameters().Length);

            CollectionAssert.AreEquivalent(exported.OrderBy(pair => pair.Key).ToList(), declared.OrderBy(pair => pair.Key).ToList());
        }

        [TestMethod]
        public void Header_DefinesTheConstantsOfTheExports()
        {
            Dictionary<string, int> defined = Constant.Matches(ReadHeader())
                .ToDictionary(match => match.Groups[1].Value, match => ParseNumber(match.Groups[2].Value));
            Dictionary<string, int> constants = typeof(TitanVaultExports).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral && field.Name.StartsWith("TITAN_VAULT_", StringComparison.Ordinal))
                .ToDictionary(field => field.Name, field => (int)field.GetRawConstantValue()!);

            CollectionAssert.AreEquivalent(constants.OrderBy(pair => pair.Key).ToList(), defined.OrderBy(pair => pair.Key).ToList());
        }

        private static string ReadHeader()
        {
            for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            {
                string header = Path.Combine(folder.FullName, "Bindings", "include", "titan_vault.h");
                if (File.Exists(header))
                {
                    return File.ReadAllText(header);
                }
            }

            throw new FileNotFoundException("Bindings/include/titan_vault.h is not above the test's folder.");
        }

        private static string StripComments(string text)
            => Regex.Replace(Regex.Replace(text, @"/\*.*?\*/", " ", RegexOptions.Singleline), @"//[^\n]*", " ");

        private static int CountParameters(string list)
            => list.Trim() is "" or "void" ? 0 : list.Split(',').Length;

        private static int ParseNumber(string text)
            => text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt32(text, 16) : int.Parse(text);
    }
}
