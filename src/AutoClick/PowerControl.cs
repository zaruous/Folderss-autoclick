using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AutoClick
{
    /// <summary>
    /// 절전 막기 두 가지와 그 가능 여부 확인.
    /// - 실행 중 막기: SetThreadExecutionState. OS 설정은 그대로 두고, 요청한 스레드(UI)가 끝나거나 Folderss가 종료되면 Windows가 저절로 풀어 준다.
    /// - 전원 옵션 바꾸기: 활성 전원 계획의 '절전 시간'·'최대 절전 시간'을 0(안 함)으로 쓴다. 영구 변경이라 원래 값을 설정에 남겨 두고, 끌 때 되돌린다.
    /// 둘 다 사용자가 비활성일 때의 자동 절전만 막는다. 덮개 닫기·전원 단추·시작 메뉴의 절전, 화면 보호기, 그룹 정책의 '컴퓨터 비활성 한도'(화면 잠금)는 막지 못한다.
    /// </summary>
    internal static class PowerControl
    {
        private const uint ES_SYSTEM_REQUIRED = 0x00000001;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;
        private const uint ES_CONTINUOUS = 0x80000000;

        private const int ACCESS_AC_POWER_SETTING_INDEX = 0;
        private const int ACCESS_DC_POWER_SETTING_INDEX = 1;
        private const uint ERROR_ACCESS_DENIED = 5;
        private const uint ERROR_ACCESS_DISABLED_BY_POLICY = 1260;

        private static readonly Guid SleepSubgroup = new Guid("238C9FA8-0AAD-41ED-83F4-97BE242C8F20");
        private static readonly Guid StandbyTimeout = new Guid("29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA");
        private static readonly Guid HibernateTimeout = new Guid("9D7815A6-7EE4-497E-8888-515A05F02364");
        private static readonly Guid[] SleepSettings = { StandbyTimeout, HibernateTimeout };

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        // SYSTEM_POWER_CAPABILITIES(76바이트)를 바이트 배열로 받아 필요한 칸만 읽는다
        [DllImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool GetPwrCapabilities([Out] byte[] capabilities);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, out uint value);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, out uint value);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, uint value);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, uint value);

        /// <summary>그룹 정책이 이 설정을 정해 두었으면 ERROR_ACCESS_DISABLED_BY_POLICY.</summary>
        [DllImport("powrprof.dll")]
        private static extern uint PowerSettingAccessCheck(int accessFlags, ref Guid powerGuid);

        // ── 확인 ──────────────────────────────────────────────

        /// <summary>이 PC가 지원하는 절전 상태. 예: "절전(S3) · 최대 절전(S4)". 읽지 못하면 그 이유.</summary>
        public static string DescribeSleepSupport(out bool canSleep)
        {
            canSleep = false;
            var caps = new byte[128];
            if (!GetPwrCapabilities(caps))
                return "절전 지원 여부를 읽지 못했습니다: " + new Win32Exception(Marshal.GetLastWin32Error()).Message;

            bool s1 = caps[3] != 0, s2 = caps[4] != 0, s3 = caps[5] != 0, s4 = caps[6] != 0, aoac = caps[20] != 0;
            var parts = new System.Collections.Generic.List<string>();
            if (aoac)
                parts.Add("모던 스탠바이(S0)");
            if (s3)
                parts.Add("절전(S3)");
            else if (s1 || s2)
                parts.Add("절전(S1/S2)");
            if (s4)
                parts.Add("최대 절전(S4)");
            canSleep = parts.Count > 0;
            return canSleep ? "이 PC의 절전 기능: " + string.Join(" · ", parts) : "이 PC는 절전 기능이 없거나 꺼져 있습니다(절전을 막을 필요가 없음).";
        }

        /// <summary>
        /// 'powercfg /requestsoverride'로 이 프로세스의 전원 요청을 무시하게 해 두었으면 그 안내, 아니면 null.
        /// 이때 실행 중 막기는 성공으로 돌아와도 효과가 없다.
        /// </summary>
        public static string CheckRequestOverride()
        {
            try
            {
                var exe = Process.GetCurrentProcess().MainModule.ModuleName;
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\PowerRequestOverride\Process"))
                {
                    if (key != null && key.GetValue(exe) != null)
                        return "Windows 설정(powercfg /requestsoverride)이 " + exe + "의 절전 방지 요청을 무시하게 되어 있어 효과가 없을 수 있습니다.";
                }
            }
            catch (Exception)
            {
                // 읽을 수 없으면 확인하지 못한 것일 뿐, 막기 자체는 시도한다
            }
            return null;
        }

        /// <summary>전원 옵션의 절전 시간을 바꿀 수 있는지. 그룹 정책으로 정해져 있으면 그 안내, 바꿀 수 있으면 null.</summary>
        public static string CheckPowerPlanPolicy()
        {
            foreach (var setting in SleepSettings)
            {
                var guid = setting;
                foreach (var access in new[] { ACCESS_AC_POWER_SETTING_INDEX, ACCESS_DC_POWER_SETTING_INDEX })
                {
                    var result = PowerSettingAccessCheck(access, ref guid);
                    if (result == ERROR_ACCESS_DISABLED_BY_POLICY)
                        return "그룹 정책(회사 관리 설정)이 절전 시간을 정해 두어 바꿀 수 없습니다.";
                    if (result != 0)
                        return "절전 시간을 바꿀 수 있는지 확인하지 못했습니다: " + new Win32Exception((int)result).Message;
                }
            }
            return null;
        }

        // ── 실행 중 막기 ──────────────────────────────────────────────

        /// <summary>
        /// 이 스레드가 끝나거나 Release할 때까지 자동 절전·화면 꺼짐을 막는다. 같은 스레드(UI)에서 불러야 한다.
        /// </summary>
        public static void KeepAwake()
        {
            if (SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED) == 0)
                throw new InvalidOperationException("Windows가 절전 방지 요청을 받지 않았습니다.");
        }

        public static void Release()
        {
            SetThreadExecutionState(ES_CONTINUOUS);
        }

        // ── 전원 옵션 바꾸기 ──────────────────────────────────────────────

        /// <summary>
        /// 활성 전원 계획의 절전·최대 절전 시간(AC·DC)을 0(안 함)으로 쓰고, 되돌릴 때 쓸 원래 값을 돌려준다.
        /// 원래 값 형식: "계획GUID;설정GUID,AC,DC;설정GUID,AC,DC". 하나라도 실패하면 이미 쓴 값을 되돌리고 예외.
        /// </summary>
        public static string DisableSleepInPowerPlan()
        {
            var policy = CheckPowerPlanPolicy();
            if (policy != null)
                throw new InvalidOperationException(policy);

            var scheme = GetActiveScheme();
            var backup = scheme.ToString("D");
            foreach (var setting in SleepSettings)
            {
                uint ac, dc;
                Check(ReadValue(scheme, setting, true, out ac), "읽기");
                Check(ReadValue(scheme, setting, false, out dc), "읽기");
                backup += ";" + setting.ToString("D") + "," + ac.ToString(CultureInfo.InvariantCulture) + "," + dc.ToString(CultureInfo.InvariantCulture);
            }

            try
            {
                foreach (var setting in SleepSettings)
                {
                    Check(WriteValue(scheme, setting, true, 0), "쓰기");
                    Check(WriteValue(scheme, setting, false, 0), "쓰기");
                }
                Check(PowerSetActiveScheme(IntPtr.Zero, ref scheme), "적용");
                foreach (var setting in SleepSettings)
                {
                    uint ac, dc;
                    Check(ReadValue(scheme, setting, true, out ac), "확인");
                    Check(ReadValue(scheme, setting, false, out dc), "확인");
                    if (ac != 0 || dc != 0)
                        throw new InvalidOperationException("값을 썼지만 적용되지 않았습니다(정책이나 보안 프로그램이 되돌렸을 수 있음).");
                }
            }
            catch (Exception)
            {
                try { Restore(backup); } catch (Exception) { }
                throw;
            }
            return backup;
        }

        /// <summary>
        /// DisableSleepInPowerPlan이 돌려준 원래 값으로 되돌린다. 그 사이 사용자가 직접 0이 아닌 값으로 바꾼 칸은 건드리지 않는다.
        /// 그 전원 계획이 지금 활성 계획일 때만 다시 적용한다.
        /// </summary>
        public static void Restore(string backup)
        {
            var parts = backup.Split(';');
            var scheme = Guid.Parse(parts[0]);
            for (var i = 1; i < parts.Length; i++)
            {
                var fields = parts[i].Split(',');
                var setting = Guid.Parse(fields[0]);
                var original = new[]
                {
                    uint.Parse(fields[1], CultureInfo.InvariantCulture),
                    uint.Parse(fields[2], CultureInfo.InvariantCulture)
                };
                for (var k = 0; k < 2; k++)
                {
                    var ac = k == 0;
                    uint current;
                    Check(ReadValue(scheme, setting, ac, out current), "읽기");
                    if (current == 0 && original[k] != 0)
                        Check(WriteValue(scheme, setting, ac, original[k]), "되돌리기");
                }
            }
            if (GetActiveScheme() == scheme)
                Check(PowerSetActiveScheme(IntPtr.Zero, ref scheme), "적용");
        }

        /// <summary>
        /// 원래 값을 남긴 뒤 Windows의 실제 값이 어떻게 되었는지. '되돌릴 칸'은 원래 0이 아니었는데 이 플러그인이 0으로 바꾼 칸이다.
        /// </summary>
        public enum PlanState
        {
            /// <summary>되돌릴 칸이 모두 아직 0.</summary>
            Applied,

            /// <summary>되돌릴 칸 중 일부를 사용자가 바꾸었다. 끄면 남은 0만 되돌린다.</summary>
            Partial,

            /// <summary>되돌릴 칸이 없다(모두 사용자가 바꾸었거나, 처음부터 모두 '안 함'이었음).</summary>
            NothingToRestore,

            /// <summary>그 전원 계획을 읽을 수 없다(삭제 등).</summary>
            Unreadable
        }

        public static PlanState GetState(string backup)
        {
            int changed = 0, stillZero = 0;
            try
            {
                var parts = backup.Split(';');
                var scheme = Guid.Parse(parts[0]);
                for (var i = 1; i < parts.Length; i++)
                {
                    var fields = parts[i].Split(',');
                    var setting = Guid.Parse(fields[0]);
                    for (var k = 0; k < 2; k++)
                    {
                        if (uint.Parse(fields[1 + k], CultureInfo.InvariantCulture) == 0)
                            continue;
                        changed++;
                        uint current;
                        Check(ReadValue(scheme, setting, k == 0, out current), "읽기");
                        if (current == 0)
                            stillZero++;
                    }
                }
            }
            catch (Exception)
            {
                return PlanState.Unreadable;
            }
            if (stillZero == 0)
                return PlanState.NothingToRestore;
            return stillZero == changed ? PlanState.Applied : PlanState.Partial;
        }

        /// <summary>원래 값을 남긴 전원 계획이 지금 활성 계획인지. 다른 계획으로 바꾸었으면 그 계획은 다시 절전한다.</summary>
        public static bool IsBackupSchemeActive(string backup)
        {
            Guid scheme;
            return Guid.TryParse(backup.Split(';')[0], out scheme) && GetActiveScheme() == scheme;
        }

        /// <summary>설정에 남은 원래 값이 Restore로 읽을 수 있는 형식인지.</summary>
        public static bool IsValidBackup(string backup)
        {
            if (string.IsNullOrEmpty(backup))
                return false;
            var parts = backup.Split(';');
            Guid guid;
            uint value;
            if (parts.Length < 2 || !Guid.TryParse(parts[0], out guid))
                return false;
            for (var i = 1; i < parts.Length; i++)
            {
                var fields = parts[i].Split(',');
                if (fields.Length != 3 || !Guid.TryParse(fields[0], out guid)
                    || !uint.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out value)
                    || !uint.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out value))
                    return false;
            }
            return true;
        }

        private static Guid GetActiveScheme()
        {
            IntPtr pointer;
            Check(PowerGetActiveScheme(IntPtr.Zero, out pointer), "활성 전원 계획 읽기");
            try
            {
                return Marshal.PtrToStructure<Guid>(pointer);
            }
            finally
            {
                LocalFree(pointer);
            }
        }

        private static uint ReadValue(Guid scheme, Guid setting, bool ac, out uint value)
        {
            var subgroup = SleepSubgroup;
            return ac
                ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value)
                : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value);
        }

        private static uint WriteValue(Guid scheme, Guid setting, bool ac, uint value)
        {
            var subgroup = SleepSubgroup;
            return ac
                ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value)
                : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value);
        }

        private static void Check(uint result, string step)
        {
            if (result == 0)
                return;
            var message = result == ERROR_ACCESS_DENIED
                ? "권한이 없습니다(관리자 권한이 필요하거나 보안 프로그램이 막음)"
                : result == ERROR_ACCESS_DISABLED_BY_POLICY
                    ? "그룹 정책이 막았습니다"
                    : new Win32Exception((int)result).Message;
            throw new InvalidOperationException("전원 설정 " + step + " 실패: " + message);
        }
    }
}
