using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace TTRec
{
    public static class DeviceManager
    {
        public static List<AudioDeviceInfo> GetActiveRenderDevices()
        {
            List<AudioDeviceInfo> result = new List<AudioDeviceInfo>();
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;
            IMMDevice defaultDevice = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());

                string defaultId = null;
                string defaultName = null;

                int hrDefault = enumerator.GetDefaultAudioEndpoint(
                    WasapiConstants.eRender,
                    WasapiConstants.eMultimedia,
                    out defaultDevice);

                if (hrDefault != WasapiConstants.S_OK || defaultDevice == null)
                {
                    hrDefault = enumerator.GetDefaultAudioEndpoint(
                        WasapiConstants.eRender,
                        WasapiConstants.eConsole,
                        out defaultDevice);
                }

                if (hrDefault == WasapiConstants.S_OK && defaultDevice != null)
                {
                    defaultDevice.GetId(out defaultId);
                    defaultName = ReadDeviceFriendlyName(defaultDevice);
                }

                int hrEnum = enumerator.EnumAudioEndpoints(
                    WasapiConstants.eRender,
                    WasapiConstants.DEVICE_STATE_ACTIVE,
                    out collection);

                if (hrEnum != WasapiConstants.S_OK || collection == null)
                {
                    Diagnostics.LogWarning(string.Format("EnumAudioEndpoints returned 0x{0:X8}", hrEnum));
                    return result;
                }

                uint count = 0;
                collection.GetCount(out count);

                if (!string.IsNullOrEmpty(defaultId))
                {
                    result.Add(new AudioDeviceInfo("", defaultName ?? "既定のデバイス", true, true));
                }

                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        int hrItem = collection.Item(i, out device);
                        if (hrItem != WasapiConstants.S_OK || device == null)
                        {
                            continue;
                        }

                        string id;
                        int hrId = device.GetId(out id);
                        if (hrId != WasapiConstants.S_OK || string.IsNullOrEmpty(id))
                        {
                            continue;
                        }

                        string name = ReadDeviceFriendlyName(device);
                        bool isDef = (!string.IsNullOrEmpty(defaultId) &&
                                      string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase));

                        result.Add(new AudioDeviceInfo(id, name, isDef, false));
                    }
                    finally
                    {
                        if (device != null)
                        {
                            Marshal.ReleaseComObject(device);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Diagnostics.LogError("Failed to enumerate render devices", ex);
            }
            finally
            {
                if (defaultDevice != null) Marshal.ReleaseComObject(defaultDevice);
                if (collection != null) Marshal.ReleaseComObject(collection);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }

            return result;
        }

        internal static IMMDevice ResolveRenderEndpoint(
            IMMDeviceEnumerator enumerator,
            string deviceId,
            out string resolvedId,
            out string friendlyName)
        {
            resolvedId = null;
            friendlyName = null;
            IMMDevice device = null;
            int hr;

            if (string.IsNullOrEmpty(deviceId))
            {
                hr = enumerator.GetDefaultAudioEndpoint(
                    WasapiConstants.eRender,
                    WasapiConstants.eMultimedia,
                    out device);

                if (hr != WasapiConstants.S_OK || device == null)
                {
                    hr = enumerator.GetDefaultAudioEndpoint(
                        WasapiConstants.eRender,
                        WasapiConstants.eConsole,
                        out device);
                }

                if (hr != WasapiConstants.S_OK || device == null)
                {
                    throw new InvalidOperationException(
                        string.Format("既定の再生デバイスが見つかりません (HRESULT: 0x{0:X8})。", hr));
                }
            }
            else
            {
                hr = enumerator.GetDevice(deviceId, out device);
                if (hr != WasapiConstants.S_OK || device == null)
                {
                    throw new InvalidOperationException(
                        string.Format("選択された再生デバイスを取得できません (HRESULT: 0x{0:X8})。", hr));
                }

                int state;
                if (device.GetState(out state) == WasapiConstants.S_OK &&
                    (state & WasapiConstants.DEVICE_STATE_ACTIVE) == 0)
                {
                    Marshal.ReleaseComObject(device);
                    throw new InvalidOperationException("選択された再生デバイスは現在有効（接続状態）ではありません。");
                }
            }

            device.GetId(out resolvedId);
            friendlyName = ReadDeviceFriendlyName(device);
            return device;
        }

        internal static string ReadDeviceFriendlyName(IMMDevice device)
        {
            if (device == null) return "不明なデバイス";

            IPropertyStore store = null;
            PROPVARIANT prop = new PROPVARIANT();
            try
            {
                int hr = device.OpenPropertyStore(WasapiConstants.STGM_READ, out store);
                if (hr != WasapiConstants.S_OK || store == null)
                {
                    return "オーディオ出力デバイス";
                }

                PROPERTYKEY key = WasapiConstants.PKEY_Device_FriendlyName;
                hr = store.GetValue(ref key, out prop);
                if (hr == WasapiConstants.S_OK &&
                    prop.vt == WasapiConstants.VT_LPWSTR &&
                    prop.pointerValue != IntPtr.Zero)
                {
                    string name = Marshal.PtrToStringUni(prop.pointerValue);
                    if (!string.IsNullOrEmpty(name))
                    {
                        return name;
                    }
                }
            }
            catch
            {
            }
            finally
            {
                try
                {
                    NativeMethods.PropVariantClear(ref prop);
                }
                catch
                {
                }
                if (store != null)
                {
                    Marshal.ReleaseComObject(store);
                }
            }
            return "オーディオ出力デバイス";
        }
    }
}
