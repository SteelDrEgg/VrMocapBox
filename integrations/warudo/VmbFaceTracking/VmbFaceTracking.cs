using System;
using System.Net;
using System.Net.Sockets;
using UnityEngine;
using Warudo.Core;
using Warudo.Core.Attributes;
using Warudo.Core.Graphs;
using Warudo.Core.Plugins;

namespace VrMocapBox.Integrations
{
    [PluginType(Id = "877c5ef1-e01d-4514-b035-ff4560772967", Name = "VMB Face Tracking",
        Description = "VMB face tracking", Author = "VrMocapBox", Version = "0.2.0",
#if VMB_PROBE
        NodeTypes = new[] { typeof(VmbProbeNode) },
#endif
        AssetTypes = new[] { typeof(VmbFaceTrackingAsset) })]
    public partial class VmbFaceTrackingPlugin : Plugin
    {
    }

#if VMB_PROBE
    [NodeType(Id = TypeId, Title = "VMB UDP Probe", Category = "VMB")]
    public class VmbProbeNode : Node
    {
        public const string TypeId = "55a12efb-6b93-4ab9-b58c-27fc58e40380";
        private UdpClient receiver;
        private int lastByte = -1;

        protected override void OnCreate()
        {
            base.OnCreate();
            receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        }

        [DataOutput]
        public int Port() => ((IPEndPoint)receiver.Client.LocalEndPoint).Port;

        [DataOutput]
        public int LastByte()
        {
            if (receiver.Client.Poll(0, SelectMode.SelectRead))
            {
                IPEndPoint sender = null;
                var bytes = receiver.Receive(ref sender);
                if (bytes.Length > 0) lastByte = bytes[0];
            }
            return lastByte;
        }

        protected override void OnDestroy()
        {
            receiver?.Dispose();
            base.OnDestroy();
        }
    }
#endif
}
