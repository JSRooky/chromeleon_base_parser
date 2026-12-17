using System;
using System.Collections.Generic;
using System.Data.SqlClient;

namespace ChromeleonCopy
{
    internal static class VaultReader
    {
        public const int Folder = 2;
        public const int Datasource = 3;
        public const int Sequence = 4;
        private const string LiveVersion = "DEADBEEF-1F0C-4377-ACDA-96AD42820E39";

        public static List<VaultNode> Load(string server, string database)
        {
            var nodes = new List<VaultNode>();
            using (var connection = new SqlConnection(ConnectionString(server, database)))
            {
                connection.Open();
                using (var command = connection.CreateCommand())
                {
                    command.CommandTimeout = 30;
                    command.CommandText = @"
SELECT
  CONVERT(varchar(36), VERSION_OBJECT_ID),
  CONVERT(varchar(36), PARENT_ID),
  NAME,
  TYPE
FROM CJ_VERSION
WHERE TYPE IN (2, 3, 4)
  AND VERSION_INVALIDATE_TXN_ID = @live";
                    command.Parameters.AddWithValue("@live", LiveVersion);
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            nodes.Add(new VaultNode
                            {
                                Id = reader.GetString(0),
                                ParentId = reader.GetString(1),
                                Name = reader.IsDBNull(2) ? "" : reader.GetString(2),
                                Kind = reader.GetInt32(3)
                            });
                        }
                    }
                }
            }

            var byId = new Dictionary<string, VaultNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes)
            {
                byId[node.Id] = node;
            }

            foreach (var node in nodes)
            {
                if (node.Kind != Folder && node.Kind != Sequence)
                {
                    continue;
                }

                var parts = new List<string>();
                var cursor = node.Kind == Folder ? node : byId.ContainsKey(node.ParentId) ? byId[node.ParentId] : null;
                while (cursor != null && cursor.Kind == Folder)
                {
                    parts.Insert(0, cursor.Name);
                    cursor = byId.ContainsKey(cursor.ParentId) ? byId[cursor.ParentId] : null;
                }

                node.FolderPath = string.Join("/", parts);
            }

            return nodes;
        }

        private static string ConnectionString(string server, string database)
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = server,
                InitialCatalog = database,
                IntegratedSecurity = true,
                ConnectTimeout = 15
            };
            return builder.ConnectionString;
        }
    }
}
