using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Xml;

namespace AXION.Services
{
    /// <summary>
    /// 开机自启计划任务。主程序与安装器共用同一份定义。
    /// schtasks.exe 创建的任务默认“电池供电不启动、拔电即停止、最长 72 小时”，会在拔电时强制结束温控进程，
    /// 因此改用任务计划程序 COM 接口直接注册完整定义（不经过临时文件）。
    /// </summary>
    public static class AutoStartTask
    {
        public const string TaskName = "AXIONAutoStart";
        internal const string Marker = "AXION autostart v2";
        private const string Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        private const int FlagValidateOnly = 1;
        private const int FlagUpdate = 4;
        private const int FlagCreateOrUpdate = 6;
        private const int LogonInteractiveToken = 3;
        private const int HrFileNotFound = unchecked((int)0x80070002);

        internal static string BuildXml(string exePath, string userSid)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
                "<Task version=\"1.2\" xmlns=\"" + Ns + "\">" +
                "<RegistrationInfo><Description>" + Marker + "</Description></RegistrationInfo>" +
                "<Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>" +
                "<Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(userSid) + "</UserId>" +
                "<LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
                "<Settings>" +
                "<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<AllowHardTerminate>false</AllowHardTerminate>" +
                "<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>" +
                "<Enabled>true</Enabled>" +
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>" +
                "</Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>\"" + SecurityElement.Escape(exePath) + "\"</Command>" +
                "<Arguments>--tray --unlock-live</Arguments></Exec></Actions></Task>";
        }

        /// <summary>
        /// 旧版任务仍带有会在拔电或 72 小时后结束进程的默认限制时返回 true。
        /// 带新版标记的任务一律不再改动，以尊重用户之后的手动调整。
        /// </summary>
        internal static bool NeedsRepair(string xml)
        {
            if (string.IsNullOrEmpty(xml)) return false;
            XmlNamespaceManager ns;
            XmlDocument doc = Parse(xml, out ns);
            if (Text(doc, ns, "/t:Task/t:RegistrationInfo/t:Description") == Marker) return false;
            // 缺省值本身就是 true / true / PT72H
            return Text(doc, ns, "/t:Task/t:Settings/t:DisallowStartIfOnBatteries") != "false"
                || Text(doc, ns, "/t:Task/t:Settings/t:StopIfGoingOnBatteries") != "false"
                || Text(doc, ns, "/t:Task/t:Settings/t:ExecutionTimeLimit") != "PT0S";
        }

        /// <summary>只替换限制项并写入标记，触发器、账户、启用状态与命令行保持原样。</summary>
        internal static string RepairXml(string xml)
        {
            XmlNamespaceManager ns;
            XmlDocument doc = Parse(xml, out ns);
            XmlElement task = doc.DocumentElement;
            XmlElement info = (XmlElement)task.SelectSingleNode("t:RegistrationInfo", ns);
            if (info == null) info = (XmlElement)task.PrependChild(doc.CreateElement("RegistrationInfo", Ns));
            Set(doc, ns, info, "Description", Marker);

            XmlElement settings = (XmlElement)task.SelectSingleNode("t:Settings", ns);
            if (settings == null)
                settings = (XmlElement)task.InsertBefore(doc.CreateElement("Settings", Ns), task.SelectSingleNode("t:Actions", ns));
            Set(doc, ns, settings, "DisallowStartIfOnBatteries", "false");
            Set(doc, ns, settings, "StopIfGoingOnBatteries", "false");
            Set(doc, ns, settings, "AllowHardTerminate", "false");
            Set(doc, ns, settings, "ExecutionTimeLimit", "PT0S");
            return doc.OuterXml;
        }

        /// <summary>任务不存在时返回 null，其余错误照常抛出。</summary>
        public static string ReadXml()
        {
            object folder = OpenRoot();
            try
            {
                object task = Call(folder, "GetTask", TaskName);
                return (string)task.GetType().InvokeMember("Xml", BindingFlags.GetProperty, null, task, null);
            }
            catch (FileNotFoundException) { return null; }
            catch (COMException ex)
            {
                if (ex.ErrorCode == HrFileNotFound) return null;
                throw;
            }
        }

        public static void Create(string exePath)
        {
            Register(BuildXml(exePath, CurrentSid()), FlagCreateOrUpdate);
        }

        /// <summary>就地修复旧任务；没有任务或无需修复时返回 false。</summary>
        public static bool RepairExisting()
        {
            string xml = ReadXml();
            if (!NeedsRepair(xml)) return false;
            Register(RepairXml(xml), FlagUpdate);
            return true;
        }

        /// <summary>仅让任务计划程序校验定义，不会注册任何任务。</summary>
        internal static void Validate(string xml)
        {
            Register(xml, FlagValidateOnly);
        }

        internal static string CurrentSid()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent()) return id.User.Value;
        }

        private static void Register(string xml, int flags)
        {
            Call(OpenRoot(), "RegisterTask", TaskName, xml, flags, null, null, LogonInteractiveToken, null);
        }

        private static object OpenRoot()
        {
            Type type = Type.GetTypeFromProgID("Schedule.Service", true);
            object service = Activator.CreateInstance(type);
            Call(service, "Connect");
            return Call(service, "GetFolder", "\\");
        }

        private static object Call(object target, string method, params object[] args)
        {
            try { return target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, args); }
            catch (TargetInvocationException ex)
            {
                if (ex.InnerException != null) throw ex.InnerException;
                throw;
            }
        }

        private static XmlDocument Parse(string xml, out XmlNamespaceManager ns)
        {
            XmlDocument doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(xml);
            ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("t", Ns);
            return doc;
        }

        private static string Text(XmlDocument doc, XmlNamespaceManager ns, string path)
        {
            XmlNode node = doc.SelectSingleNode(path, ns);
            return node != null ? node.InnerText.Trim() : null;
        }

        private static void Set(XmlDocument doc, XmlNamespaceManager ns, XmlElement parent, string name, string value)
        {
            XmlNode node = parent.SelectSingleNode("t:" + name, ns);
            if (node == null) node = parent.AppendChild(doc.CreateElement(name, Ns));
            node.InnerText = value;
        }
    }
}
