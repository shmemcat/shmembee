#pragma warning disable CA1305 // Diagnostic numeric values are machine-readable JSON strings.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Shmembee.Windows;
using Vanara.PInvoke;
using static Vanara.PInvoke.Ole32;
using static Vanara.PInvoke.PortableDeviceApi;

namespace Shmembee.WpdSidecar
{
    internal sealed class WpdSession : IWpdSession
    {
        private const int EnumerationBatchSize = 128;
        private const long MaximumReadBytes = 64 * 1024 * 1024;
        private static PROPERTYKEY ObjectName =
            Key(new Guid("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C"), 4);
        private static PROPERTYKEY ObjectOriginalFileName =
            Key(new Guid("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C"), 12);
        private static PROPERTYKEY ObjectContentType =
            Key(new Guid("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C"), 7);
        private static PROPERTYKEY DefaultResource =
            Key(new Guid("E81E79BE-34F0-41BF-B53F-F1A06AE87842"), 0);
        private static readonly Guid FolderContentType =
            new Guid("27E2E392-A111-48E0-AB0C-E17705A05F85");
        private static PROPERTYKEY WpdClientName =
            Key(new Guid("204D9F0C-2292-4080-9F42-40664E70F859"), 2);
        private static PROPERTYKEY WpdClientMajor =
            Key(new Guid("204D9F0C-2292-4080-9F42-40664E70F859"), 3);
        private static PROPERTYKEY WpdClientMinor =
            Key(new Guid("204D9F0C-2292-4080-9F42-40664E70F859"), 4);

        private readonly IPortableDevice device;
        private readonly IPortableDeviceContent? content;
        private readonly IPortableDeviceProperties? properties;
        private readonly IPortableDeviceResources? resources;
        private readonly IPortableDeviceKeyCollection? infoKeys;
        private readonly IPortableDeviceKeyCollection? nameKeys;
        private readonly WpdDiagnosticJournal? journal;

        private WpdSession(
            string deviceId,
            IPortableDevice device,
            WpdDiagnosticJournal? journal)
        {
            DeviceId = deviceId;
            this.device = device;
            this.journal = journal;
            try
            {
                content = Timed("IPortableDevice.Content", () => device.Content());
                properties = Timed("IPortableDeviceContent.Properties", () => content.Properties());
                resources = Timed("IPortableDeviceContent.Transfer", () => content.Transfer());
                infoKeys = CreateKeyCollection(ObjectOriginalFileName, ObjectName, ObjectContentType);
                nameKeys = CreateKeyCollection(ObjectOriginalFileName, ObjectName);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public string DeviceId { get; }

        public static WpdSession Open(
            string exactName,
            WpdDiagnosticJournal? journal)
        {
            var timer = Stopwatch.StartNew();
            IPortableDeviceManager manager =
                (IPortableDeviceManager)new PortableDeviceManager();
            List<string> matches;
            try
            {
                uint count = 0;
                manager.GetDevices(null, ref count).ThrowIfFailed();
                string[] ids = count == 0 ? Array.Empty<string>() : new string[count];
                if (count > 0)
                {
                    manager.GetDevices(ids, ref count).ThrowIfFailed();
                }

                matches = new List<string>();
                var topology = new List<string>();
                int actualCount = Math.Min((int)count, ids.Length);
                for (int index = 0; index < actualCount; index++)
                {
                    string id = ids[index];
                    if (string.IsNullOrEmpty(id))
                    {
                        continue;
                    }

                    uint length = 0;
                    manager.GetDeviceFriendlyName(id, null, ref length).ThrowIfFailed();
                    var chars = new StringBuilder((int)length);
                    if (length > 0)
                    {
                        manager.GetDeviceFriendlyName(id, chars, ref length).ThrowIfFailed();
                    }

                    string name = chars.ToString();
                    topology.Add(id + "|" + name);
                    if (string.Equals(name, exactName, StringComparison.Ordinal))
                    {
                        matches.Add(id);
                    }
                }

                journal?.Write("sidecar", "device.topology", WpdDiagnosticJournal.Data(
                    "requestedName", exactName,
                    "deviceCount", actualCount.ToString(),
                    "devices", string.Join(";", topology)));
            }
            finally
            {
                ReleaseComQuietly(manager);
            }

            if (matches.Count != 1)
            {
                throw new InvalidOperationException(
                    "Expected exactly one device named '"
                        + exactName + "', found " + matches.Count + ".");
            }

            IPortableDeviceValues values =
                (IPortableDeviceValues)new PortableDeviceValues();
            IPortableDevice? device = null;
            try
            {
                values.SetStringValue(in WpdClientName, "Shmembee WPD Sidecar");
                values.SetUnsignedIntegerValue(in WpdClientMajor, 1);
                values.SetUnsignedIntegerValue(in WpdClientMinor, 0);
                device = (IPortableDevice)new PortableDevice();
                device.Open(matches[0], values);
            }
            catch
            {
                ReleaseComQuietly(device);
                throw;
            }
            finally
            {
                ReleaseComQuietly(values);
            }

            timer.Stop();
            journal?.Write("sidecar", "wpd.call", WpdDiagnosticJournal.Data(
                "call", "IPortableDevice.Open",
                "elapsedMs", timer.ElapsedMilliseconds.ToString(),
                "deviceId", matches[0]));
            return new WpdSession(matches[0], device, journal);
        }

        public IEnumerable<string> Children(string parent)
        {
            var timer = Stopwatch.StartNew();
            IEnumPortableDeviceObjectIDs enumerator =
                content!.EnumObjects(0, parent, null);
            int count = 0;
            try
            {
                var ids = new string[EnumerationBatchSize];
                while (true)
                {
                    HRESULT hr = enumerator.Next(
                        (uint)ids.Length,
                        ids,
                        out uint fetched);
                    if (hr.Failed)
                    {
                        hr.ThrowIfFailed();
                    }

                    if (fetched == 0)
                    {
                        break;
                    }

                    int batchCount = Math.Min((int)fetched, ids.Length);
                    for (int index = 0; index < batchCount; index++)
                    {
                        if (!string.IsNullOrEmpty(ids[index]))
                        {
                            count++;
                            yield return ids[index];
                        }
                    }

                    if (hr == HRESULT.S_FALSE)
                    {
                        break;
                    }
                }
            }
            finally
            {
                timer.Stop();
                journal?.Write("sidecar", "wpd.call", WpdDiagnosticJournal.Data(
                    "call", "EnumObjects/Next",
                    "parentId", parent,
                    "objectCount", count.ToString(),
                    "elapsedMs", timer.ElapsedMilliseconds.ToString()));
                ReleaseComQuietly(enumerator);
            }
        }

        public WpdObjectInfo Info(string objectId)
        {
            IPortableDeviceValues values = properties!.GetValues(objectId, infoKeys!);
            try
            {
                bool isFolder = false;
                try
                {
                    PROPERTYKEY contentTypeKey = ObjectContentType;
                    isFolder = values.GetGuidValue(in contentTypeKey) == FolderContentType;
                }
                catch (COMException)
                {
                    isFolder = false;
                }

                string name = ReadPreferredName(values, preferObjectNameFirst: isFolder);
                return new WpdObjectInfo(name, isFolder);
            }
            finally
            {
                ReleaseComQuietly(values);
            }
        }

        public string Name(string objectId)
        {
            IPortableDeviceValues values = properties!.GetValues(objectId, nameKeys!);
            try
            {
                return ReadPreferredName(values, preferObjectNameFirst: false);
            }
            finally
            {
                ReleaseComQuietly(values);
            }
        }

        public byte[] Read(string objectId)
        {
            PROPERTYKEY resource = DefaultResource;
            uint optimal = 0;
            IStream stream;
            var openTimer = Stopwatch.StartNew();
            try
            {
                stream = resources!.GetStream(
                    objectId, in resource, STGM.STGM_READ, out optimal);
            }
            finally
            {
                openTimer.Stop();
                journal?.Write("sidecar", "wpd.call", WpdDiagnosticJournal.Data(
                    "call", "IPortableDeviceResources.GetStream",
                    "objectId", objectId,
                    "elapsedMs", openTimer.ElapsedMilliseconds.ToString()));
            }

            try
            {
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[Math.Max(4096, Math.Min(optimal, 1024 * 1024))];
                    IntPtr readPtr = Marshal.AllocCoTaskMem(sizeof(int));
                    try
                    {
                        long total = 0;
                        while (true)
                        {
                            stream.Read(buffer, buffer.Length, readPtr);
                            int read = Marshal.ReadInt32(readPtr);
                            if (read == 0)
                            {
                                break;
                            }

                            total += read;
                            if (total > MaximumReadBytes)
                            {
                                throw new IOException(
                                    "WPD object '" + objectId + "' exceeds the maximum supported read size.");
                            }

                            output.Write(buffer, 0, read);
                        }
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(readPtr);
                    }

                    return output.ToArray();
                }
            }
            finally
            {
                ReleaseComQuietly(stream);
            }
        }

        public void Dispose()
        {
            try
            {
                device.Close();
            }
            catch (Exception exception)
            {
                var data = WpdDiagnosticJournal.Data("cleanup", "IPortableDevice.Close");
                WpdDiagnosticJournal.AddException(data, exception);
                journal?.Write("sidecar", "cleanup.failure", data);
            }
            finally
            {
                Release(nameKeys, "nameKeys");
                Release(infoKeys, "infoKeys");
                Release(resources, "resources");
                Release(properties, "properties");
                Release(content, "content");
                Release(device, "device");
            }
        }

        private static string ReadPreferredName(
            IPortableDeviceValues values,
            bool preferObjectNameFirst)
        {
            PROPERTYKEY first = preferObjectNameFirst ? ObjectName : ObjectOriginalFileName;
            PROPERTYKEY second = preferObjectNameFirst ? ObjectOriginalFileName : ObjectName;
            try
            {
                return values.GetStringValue(in first);
            }
            catch (COMException)
            {
                return values.GetStringValue(in second);
            }
        }

        private static IPortableDeviceKeyCollection CreateKeyCollection(params PROPERTYKEY[] keys)
        {
            IPortableDeviceKeyCollection collection =
                (IPortableDeviceKeyCollection)new PortableDeviceKeyCollection();
            foreach (PROPERTYKEY key in keys)
            {
                PROPERTYKEY copy = key;
                collection.Add(in copy);
            }

            return collection;
        }

        private T Timed<T>(string call, Func<T> action)
        {
            var timer = Stopwatch.StartNew();
            try
            {
                return action();
            }
            finally
            {
                timer.Stop();
                journal?.Write("sidecar", "wpd.call", WpdDiagnosticJournal.Data(
                    "call", call,
                    "elapsedMs", timer.ElapsedMilliseconds.ToString()));
            }
        }

        private void Release(object? value, string name)
        {
            if (value == null)
            {
                return;
            }

            try
            {
                if (Marshal.IsComObject(value))
                {
                    Marshal.FinalReleaseComObject(value);
                }
            }
            catch (Exception exception)
            {
                var data = WpdDiagnosticJournal.Data("cleanup", "release-" + name);
                WpdDiagnosticJournal.AddException(data, exception);
                journal?.Write("sidecar", "cleanup.failure", data);
            }
        }

        private static void ReleaseComQuietly(object? value)
        {
            if (value == null)
            {
                return;
            }

            try
            {
                if (Marshal.IsComObject(value))
                {
                    Marshal.ReleaseComObject(value);
                }
            }
            catch
            {
            }
        }

        private static PROPERTYKEY Key(Guid fmtid, uint pid) =>
            new PROPERTYKEY(fmtid, pid);
    }
}
