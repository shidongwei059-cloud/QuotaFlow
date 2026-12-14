using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace QuotaFlow
{
    // Only use the system SQLite library and open existing databases read-only.
    static class Gravity
    {
        const string Library = "winsqlite3.dll";
        [DllImport(Library)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Library)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr stmt, IntPtr tail);
        [DllImport(Library)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Library)] static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Library)] static extern int sqlite3_close(IntPtr db);
        [DllImport(Library)] static extern IntPtr sqlite3_column_text16(IntPtr stmt, int col);
        [DllImport(Library)] static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
        [DllImport(Library)] static extern int sqlite3_column_bytes(IntPtr stmt, int col);

        static string Field(IntPtr row, int index)
        {
            return Marshal.PtrToStringUni(sqlite3_column_text16(row, index)) ?? "";
        }

        static void Query(string path, string sql, Action<IntPtr> read)
        {
            IntPtr db = IntPtr.Zero, stmt = IntPtr.Zero;
            try
            {
                bool wal=File.Exists(path+"-wal") && new FileInfo(path+"-wal").Length>0;
                if (wal && !File.Exists(path+"-shm")) throw new IOException();
                string uri=new Uri(Path.GetFullPath(path)).AbsoluteUri+(wal ? "?mode=ro" : "?mode=ro&immutable=1");
                if (sqlite3_open_v2(Encoding.UTF8.GetBytes(uri + "\0"), out db, 1 | 0x40, IntPtr.Zero) != 0 ||
                    sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(sql + "\0"), -1, out stmt, IntPtr.Zero) != 0)
                    throw new InvalidDataException();
                int code;
                while ((code = sqlite3_step(stmt)) == 100) read(stmt);
                if (code != 101) throw new IOException();
            }
            finally
            {
                if (stmt != IntPtr.Zero) sqlite3_finalize(stmt);
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
        }

        public static List<Session> Summaries(string path)
        {
            var result = new List<Session>();
            var columns = new HashSet<string>();
            Query(path, "PRAGMA table_info(conversation_summaries)", r => columns.Add(Field(r,1)));
            string optional = (columns.Contains("title") ? ",title" : ",''") +
                (columns.Contains("parent_conversation_id") ? ",parent_conversation_id" : ",''");
            Query(path, "SELECT conversation_id,workspace_uris,status,killed,not_fully_idle," +
                "strftime('%s',last_modified_time)" + optional + " FROM conversation_summaries WHERE step_count > 0", row =>
            {
                Guid id;
                long seconds;
                if (!Guid.TryParse(Field(row, 0), out id) || !long.TryParse(Field(row, 5), out seconds)) return;
                var s = new Session { Key = id.ToString(), Updated = Json.Epoch(seconds), Tool = "Antigravity" };
                s.Id = id.ToString();
                s.Title = Reader.Clean(Field(row,6),80);
                s.Parent = Field(row,7);
                var status = Field(row, 2).ToUpperInvariant();
                if (Field(row, 3) == "1" || status.EndsWith("_CANCELLED")) s.State = "已停止";
                else if (status.EndsWith("_ERROR") || status.EndsWith("_FAILED")) s.State = "失败";
                else if (status.Contains("WAITING_FOR_USER") || status.Contains("PENDING_APPROVAL")) s.State = "待确认";
                else if (status.EndsWith("_THINKING")) s.State = "思考中";
                else if (status.EndsWith("_RUNNING") || Field(row, 4) == "1") s.State = "运行中";
                string dirs = Field(row, 1);
                if (dirs.StartsWith("["))
                {
                    var entries = new JavaScriptSerializer().Deserialize<string[]>(dirs);
                    foreach (var entry in entries)
                    {
                        Uri uri;
                        if (Uri.TryCreate(entry, UriKind.Absolute, out uri) && uri.IsFile)
                        {
                            s.Project = uri.LocalPath;
                            break;
                        }
                    }
                }
                result.Add(s);
            });
            return result;
        }

        public static void Steps(string file, Session s)
        {
            Query(file, "SELECT metadata FROM steps WHERE step_type=15 ORDER BY idx", row =>
            {
                int size = sqlite3_column_bytes(row, 0);
                if (size <= 0 || size >= 2097152) return;
                var bytes = new byte[size];
                Marshal.Copy(sqlite3_column_blob(row, 0), bytes, 0, size);
                Generation(bytes, s);
            });
        }

        // Protobuf metadata: field 1 is the timestamp, 9 contains token counts, 11 the model.
        public static void Generation(byte[] bytes, Session s)
        {
            var meta = new Fields(bytes);
            var tokens = meta.Block(9);
            var date = Json.Epoch(meta.Block(1).Number(1));
            if (date == DateTime.MinValue || tokens.Number(1) < 0 || tokens.Number(1) != meta.Number(11)) return;
            long input = tokens.Number(2, 0), output = tokens.Number(3, 0), hit = tokens.Number(5);
            if (Math.Max(Math.Max(input, output), hit) > 100000000) return;
            switch (tokens.Number(1))
            {
                case 1535: case 1534: case 1533: s.Model = "gemini-4-neon"; break;
                case 1528: case 1525: s.Model = "gemini-4-hydrogen"; break;
                case 1530: s.Model = "gemini-4-hydrogen-tiered-high"; break;
                case 1402: s.Model = "claude-opus-5-5-high"; break;
                case 1401: s.Model = "claude-opus-5-5-medium"; break;
                case 1404: s.Model = "claude-sonnet-5-5-medium"; break;
                default: s.Model = "Antigravity · " + tokens.Number(1); break;
            }
            s.Record(date, new Usage(input + Math.Max(hit, 0), output, hit));
            s.Log(date,"生成完成");
        }

        class Fields
        {
            readonly Dictionary<long, long> numbers = new Dictionary<long, long>();
            readonly Dictionary<long, byte[]> blocks = new Dictionary<long, byte[]>();

            static long Varint(byte[] data, ref int pos)
            {
                long n = 0;
                for (int shift = 0; shift < 64 && pos < data.Length; shift += 7)
                {
                    int b = data[pos++];
                    n |= (long)(b & 127) << shift;
                    if (b < 128) return n;
                }
                throw new InvalidDataException();
            }

            public Fields(byte[] data)
            {
                int pos = 0;
                while (pos < data.Length)
                {
                    long tag = Varint(data, ref pos);
                    long field = tag >> 3;
                    switch (tag & 7)
                    {
                        case 0: numbers[field] = Varint(data, ref pos); break;
                        case 1: pos += 8; break;
                        case 2:
                            long len = Varint(data, ref pos);
                            if (len < 0 || len > data.Length - pos) throw new InvalidDataException();
                            if (field == 1 || field == 9)
                            {
                                byte[] part = new byte[len];
                                Array.Copy(data, pos, part, 0, len);
                                blocks[field] = part;
                            }
                            pos += (int)len;
                            break;
                        case 5: pos += 4; break;
                        default: throw new InvalidDataException();
                    }
                    if (pos > data.Length) throw new InvalidDataException();
                }
            }

            public long Number(int field, long fallback = -1)
            {
                long n;
                return numbers.TryGetValue(field, out n) && n >= 0 ? n : fallback;
            }

            public Fields Block(int field)
            {
                byte[] data;
                return new Fields(blocks.TryGetValue(field, out data) ? data : new byte[0]);
            }
        }
    }
}
