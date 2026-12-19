using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Hajimi
{
    internal static class ConversationTitle
    {
        private const string Library = "winsqlite3.dll";
        private const int ReadOnly = 1, OpenUri = 0x40, Row = 100;
        private const string Query = "SELECT title FROM conversation_summaries " +
            "WHERE conversation_id = ? AND typeof(title) = 'text' LIMIT 1";

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int bytes, out IntPtr stmt, IntPtr tail);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int sqlite3_bind_text16(IntPtr stmt, int index, string text, int bytes, IntPtr destructor);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr stmt);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text16(IntPtr stmt, int index);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_bytes16(IntPtr stmt, int index);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr stmt);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr db);

        internal static string Find(string conversationId)
        {
            string home = Environment.GetEnvironmentVariable("USERPROFILE");
            if (string.IsNullOrEmpty(home)) return null;
            return Find(conversationId, Path.Combine(home, @".gemini\antigravity\conversation_summaries.db"));
        }

        internal static string Find(string conversationId, string database)
        {
            Guid id;
            if (conversationId == null || conversationId.Length != 36 ||
                !Guid.TryParseExact(conversationId, "D", out id) || !File.Exists(database)) return null;
            try
            {
                // An idle, checkpointed database may have no WAL side files.
                // Use a read-only snapshot in that case so SQLite creates none.
                using (var stream = File.Open(database, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    stream.Position = 18;
                    if (stream.ReadByte() == 2)
                    {
                        if (!File.Exists(database + "-wal"))
                        {
                            DateTime stamp = File.GetLastWriteTimeUtc(database);
                            string uri = new Uri(Path.GetFullPath(database)).AbsoluteUri + "?immutable=1";
                            string value = Read(uri, id.ToString("D"), ReadOnly | OpenUri);
                            return File.Exists(database + "-wal") || File.GetLastWriteTimeUtc(database) != stamp ? null : value;
                        }
                        if (!File.Exists(database + "-shm")) return null;
                    }
                }
                return Read(database, id.ToString("D"), ReadOnly);
            }
            catch (Exception) { return null; } // Missing SQLite, unsupported schema or busy file.
        }

        private static string Read(string database, string id, int flags)
        {
            IntPtr db = IntPtr.Zero, stmt = IntPtr.Zero;
            try
            {
                byte[] file = Encoding.UTF8.GetBytes(database + "\0");
                if (sqlite3_open_v2(file, out db, flags, IntPtr.Zero) != 0 ||
                    sqlite3_prepare16_v2(db, Query, -1, out stmt, IntPtr.Zero) != 0 ||
                    sqlite3_bind_text16(stmt, 1, id, -1, new IntPtr(-1)) != 0 ||
                    sqlite3_step(stmt) != Row) return null;
                IntPtr text = sqlite3_column_text16(stmt, 0);
                int bytes = sqlite3_column_bytes16(stmt, 0);
                if (text == IntPtr.Zero || bytes <= 0 || bytes > 8192) return null;
                string value = Marshal.PtrToStringUni(text, bytes / 2);
                value = Regex.Replace(value, @"[\s\p{Cc}\u202A-\u202E\u2066-\u2069]+", " ").Trim();
                return value.Length == 0 ? null : value;
            }
            finally
            {
                if (stmt != IntPtr.Zero) sqlite3_finalize(stmt);
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
        }
    }
}
