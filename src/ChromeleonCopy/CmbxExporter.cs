using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace ChromeleonCopy
{
    internal static class CmbxExporter
    {
        private const string ChromeleonBin = @"C:\Program Files (x86)\Thermo\Chromeleon\bin";
        private static readonly HashSet<string> ResolveGuard = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool resolveHooked;
        private static object cacheScope;

        public static void Export(string database, string folderPath, string sequenceName, string destination, Action<int> progress)
        {
            EnsureChromeleon();
            string target = Path.Combine(destination, sequenceName + ".cmbx");
            var engineAssembly = Assembly.LoadFrom(Path.Combine(ChromeleonBin, "Dionex.BackupRestore.Engine.dll"));
            var backupType = engineAssembly.GetType("Dionex.BackupRestore.Engine.Backup");
            object engine = backupType.GetMethod("GetBackupEngine").Invoke(null, new object[] { false, new Version(2, 0) });
            var uris = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(typeof(Uri)));
            uris.Add(SequenceUri(database, folderPath, sequenceName));
            object options = Enum.Parse(engineAssembly.GetType("Dionex.BackupRestore.Engine.BackupOptions"), "IncludeAllData");
            BackupCall.Label = folderPath + "/" + sequenceName;
            BackupCall.Progress = progress;
            BackupCall.LastPercent = -1;
            try
            {
                BackupCall.Start(engine, uris, target, options);
            }
            finally
            {
                BackupCall.Progress = null;
            }

            var info = new FileInfo(target);
            if (!info.Exists || info.Length < 1000)
            {
                if (info.Exists)
                {
                    info.Delete();
                }

                throw new InvalidOperationException("Chromeleon не записал cmbx для " + sequenceName + ".");
            }
        }

        private static Uri SequenceUri(string database, string folderPath, string sequenceName)
        {
            var segments = new List<string> { Environment.MachineName.ToLowerInvariant(), database };
            segments.AddRange(folderPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries));
            segments.Add(sequenceName + ".seq");
            string path = string.Join("/", segments.Select(Uri.EscapeDataString));
            return new Uri("chrom://" + path);
        }

        private static void EnsureChromeleon()
        {
            if (!resolveHooked)
            {
                AppDomain.CurrentDomain.AssemblyResolve += ResolveChromeleonAssembly;
                resolveHooked = true;
            }

            if (cacheScope != null)
            {
                return;
            }

            var common = Assembly.LoadFrom(Path.Combine(ChromeleonBin, "Dionex.Chromeleon.Common.dll"));
            Type logon = common.GetType("Dionex.Chromeleon.Common.UserManagement.Logon.LogonData");
            logon.GetMethod("DoOperatingSystemLogon").Invoke(null, null);
            var data = Assembly.LoadFrom(Path.Combine(ChromeleonBin, "Dionex.DataAccess.dll"));
            Type cacheType = data.GetType("Dionex.Chromeleon.Data.ItemCache");
            object cache = Activator.CreateInstance(cacheType);
            cacheScope = Activator.CreateInstance(data.GetType("Dionex.Chromeleon.Data.CacheScope"), cache);
        }

        private static Assembly ResolveChromeleonAssembly(object sender, ResolveEventArgs args)
        {
            string name = args.Name.Split(',')[0];
            if (name.StartsWith("System", StringComparison.Ordinal) || !ResolveGuard.Add(name))
            {
                return null;
            }

            try
            {
                string path = Path.Combine(ChromeleonBin, name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            }
            finally
            {
                ResolveGuard.Remove(name);
            }
        }

        private static class BackupCall
        {
            public static string Label;
            public static Action<int> Progress;
            public static int LastPercent;

            public static void Start(object engine, object uris, string path, object options)
            {
                EventInfo progressEvent = engine.GetType().GetEvent("ProgressUpdated");
                Delegate handler = null;
                if (progressEvent != null)
                {
                    Type argsType = progressEvent.EventHandlerType.GetMethod("Invoke").GetParameters()[1].ParameterType;
                    var method = new DynamicMethod("OnProgress", typeof(void), new[] { typeof(object), argsType }, typeof(BackupCall), true);
                    ILGenerator il = method.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Call, typeof(BackupCall).GetMethod("Report", BindingFlags.Public | BindingFlags.Static));
                    il.Emit(OpCodes.Ret);
                    handler = method.CreateDelegate(progressEvent.EventHandlerType);
                    progressEvent.AddEventHandler(engine, handler);
                }

                try
                {
                    MethodInfo start = engine.GetType().GetMethods().First(item => item.Name == "Start" && item.GetParameters().Length == 8);
                    start.Invoke(engine, new object[] { uris, path, "", "", options, false, null, null });
                }
                finally
                {
                    if (handler != null)
                    {
                        progressEvent.RemoveEventHandler(engine, handler);
                    }
                }
            }

            public static void Report(object args)
            {
                PropertyInfo property = args.GetType().GetProperty("Progress");
                double value = property == null ? 0 : Convert.ToDouble(property.GetValue(args, null));
                if (value <= 1)
                {
                    value *= 100;
                }

                int done = Math.Max(0, Math.Min(100, (int)value));
                if (done == LastPercent)
                {
                    return;
                }

                LastPercent = done;
                Action<int> callback = Progress;
                if (callback != null)
                {
                    callback(done);
                }
            }
        }
    }
}
