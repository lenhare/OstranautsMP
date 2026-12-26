using System;

namespace OstranautsMultiplayer.Network
{
    public enum PacketType
    {
        Handshake = 1,
        AssignCrew = 2,
        CrewTransformState = 3,
        ChatMessage = 4,
        SpawnCrew = 5,
        TimeState = 6,
        InteractionOrder = 7,
        ItemTransfer = 8
    }

    [Serializable]
    public class NetEnvelope
    {
        public PacketType Type { get; set; }
        public string Payload { get; set; }
    }

    [Serializable]
    public class HandshakePacket
    {
        public string PlayerName { get; set; }
        public string ModVersion { get; set; }
    }

    [Serializable]
    public class AssignCrewPacket
    {
        public string CrewId { get; set; }
        public string CrewName { get; set; }
    }

    [Serializable]
    public class SpawnCrewPacket
    {
        public string CrewId { get; set; }
        public string CrewName { get; set; }
        public string BodyType { get; set; }
        public string[] FaceParts { get; set; }
        public string ShipRegId { get; set; }
        public float LocalX { get; set; }
        public float LocalY { get; set; }
        public float LocalZ { get; set; }
        public bool AssignToClient { get; set; }
    }

    [Serializable]
    public class CrewTransformStatePacket
    {
        public string CrewId { get; set; }
        public string ShipRegId { get; set; }
        public float LocalX { get; set; }
        public float LocalY { get; set; }
        public float LocalZ { get; set; }
        public float RotZ { get; set; }
        public int AnimStateId { get; set; }
    }

    [Serializable]
    public class TimeStatePacket
    {
        public bool IsPaused { get; set; }
        public float TimeScale { get; set; }
    }

    [Serializable]
    public class ChatMessagePacket
    {
        public string Sender { get; set; }
        public string Text { get; set; }
    }

    [Serializable]
    public class InteractionOrderPacket
    {
        public string ActorCrewId { get; set; }
        public string TargetId { get; set; }
        public string TargetName { get; set; }
        public string TargetShipRegId { get; set; }
        public float TargetLocalX { get; set; }
        public float TargetLocalY { get; set; }
        public string InteractionName { get; set; }
        public bool IsInsert { get; set; }
        public bool IsUrgent { get; set; }
    }

    public enum ItemTransferAction
    {
        SlotAdd = 1,
        ContainerAdd = 2,
        DropToFloor = 3
    }

    [Serializable]
    public class ItemTransferPacket
    {
        public ItemTransferAction Action { get; set; }
        public string ItemId { get; set; }
        public string ItemTemplateName { get; set; }
        public string ItemName { get; set; }
        public string TargetOwnerId { get; set; }
        public string RootOwnerId { get; set; }
        public string SlotName { get; set; }
        public int GridX { get; set; }
        public int GridY { get; set; }
        public string ShipRegId { get; set; }
        public float LocalX { get; set; }
        public float LocalY { get; set; }
        public float LocalZ { get; set; }
    }
}
