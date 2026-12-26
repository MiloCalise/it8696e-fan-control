using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GpuFanControl
{
    public struct GpuTemps
    {
        public bool Valid;
        public int EdgeC;
        public int HotspotC;
        public int VramC;
        public string GpuName;
    }

    public sealed class AdlSensorReader : IDisposable
    {
        private const int PMLOG_TEMPERATURE_EDGE = 8;
        private const int PMLOG_TEMPERATURE_MEM = 9;
        private const int PMLOG_TEMPERATURE_HOTSPOT = 27;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr ADL_MAIN_MALLOC_CALLBACK(int iSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLSingleSensorData
        {
            public int supported;
            public int value;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLPMLogDataOutput
        {
            public int size;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
            public ADLSingleSensorData[] sensors;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct AdapterInfo
        {
            public int iSize;
            public int iAdapterIndex;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strUDID;
            public int iBusNumber;
            public int iDeviceNumber;
            public int iFunctionNumber;
            public int iVendorID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strAdapterName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strDisplayName;
            public int iPresent;
            public int iExist;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strDriverPath;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strDriverPathExt;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strPNPString;
            public int iOSDisplayIndex;
        }

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_Main_Control_Create(ADL_MAIN_MALLOC_CALLBACK callback, int iEnumConnectedAdapters, out IntPtr context);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_Main_Control_Destroy(IntPtr context);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int numAdapters);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr context, IntPtr info, int iInputSize);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int iAdapterIndex, ref ADLPMLogDataOutput lpData);

        private readonly ADL_MAIN_MALLOC_CALLBACK _allocDelegate;
        private IntPtr _context = IntPtr.Zero;
        private int _adapterIndex = -1;
        private string _gpuName = "AMD GPU";

        public AdlSensorReader()
        {
            _allocDelegate = Alloc;
            Initialize();
        }

        private static IntPtr Alloc(int size)
        {
            return Marshal.AllocHGlobal(size);
        }

        public bool Initialize()
        {
            Close();
            try
            {
                if (ADL2_Main_Control_Create(_allocDelegate, 1, out _context) != 0 || _context == IntPtr.Zero)
                    return false;

                int num = 0;
                if (ADL2_Adapter_NumberOfAdapters_Get(_context, out num) != 0 || num <= 0)
                    return false;

                int structSize = Marshal.SizeOf(typeof(AdapterInfo));
                IntPtr ptr = Marshal.AllocHGlobal(structSize * num);
                try
                {
                    if (ADL2_Adapter_AdapterInfo_Get(_context, ptr, structSize * num) != 0)
                        return false;

                    var seenBus = new HashSet<int>();
                    for (int i = 0; i < num; i++)
                    {
                        var ai = (AdapterInfo)Marshal.PtrToStructure(IntPtr.Add(ptr, i * structSize), typeof(AdapterInfo));
                        if (ai.iVendorID == 1002 && !seenBus.Contains(ai.iBusNumber))
                        {
                            seenBus.Add(ai.iBusNumber);
                            var probe = new ADLPMLogDataOutput { sensors = new ADLSingleSensorData[256] };
                            if (ADL2_New_QueryPMLogData_Get(_context, ai.iAdapterIndex, ref probe) == 0)
                            {
                                bool hasHotspot = probe.sensors[PMLOG_TEMPERATURE_HOTSPOT].supported != 0;
                                bool hasMem = probe.sensors[PMLOG_TEMPERATURE_MEM].supported != 0;
                                if (hasHotspot || hasMem)
                                {
                                    _adapterIndex = ai.iAdapterIndex;
                                    _gpuName = string.IsNullOrWhiteSpace(ai.strAdapterName) ? "AMD GPU" : ai.strAdapterName.Trim();
                                    return true;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
            catch
            {
                Close();
            }
            return false;
        }

        public GpuTemps Read()
        {
            if (_context == IntPtr.Zero || _adapterIndex < 0)
            {
                if (!Initialize())
                    return new GpuTemps { Valid = false, GpuName = _gpuName };
            }

            try
            {
                var data = new ADLPMLogDataOutput { sensors = new ADLSingleSensorData[256] };
                int rc = ADL2_New_QueryPMLogData_Get(_context, _adapterIndex, ref data);
                if (rc != 0)
                    return new GpuTemps { Valid = false, GpuName = _gpuName };

                int edge = data.sensors[PMLOG_TEMPERATURE_EDGE].supported != 0 ? data.sensors[PMLOG_TEMPERATURE_EDGE].value : 0;
                int vram = data.sensors[PMLOG_TEMPERATURE_MEM].supported != 0 ? data.sensors[PMLOG_TEMPERATURE_MEM].value : 0;
                int hotspot = data.sensors[PMLOG_TEMPERATURE_HOTSPOT].supported != 0 ? data.sensors[PMLOG_TEMPERATURE_HOTSPOT].value : edge;

                if (hotspot <= 0 && vram <= 0)
                    return new GpuTemps { Valid = false, GpuName = _gpuName };

                return new GpuTemps
                {
                    Valid = true,
                    EdgeC = edge,
                    HotspotC = hotspot,
                    VramC = vram,
                    GpuName = _gpuName
                };
            }
            catch
            {
                return new GpuTemps { Valid = false, GpuName = _gpuName };
            }
        }

        public void Close()
        {
            if (_context != IntPtr.Zero)
            {
                try { ADL2_Main_Control_Destroy(_context); } catch { }
                _context = IntPtr.Zero;
            }
            _adapterIndex = -1;
        }

        public void Dispose()
        {
            Close();
        }
    }
}
