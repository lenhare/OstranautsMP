using System;
using System.Collections.Generic;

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
        ItemTransfer = 8,
        SaveTransferStart = 9,
        SaveTransferChunk = 10,
        SaveTransferEnd = 11,
        SaveLoadedReady = 12,
        WorkTaskSync = 13,
        WorldPartSync = 14,
        CrewVitalsSync = 15,
        NpcBatchState = 16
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
    public class ContainedItemData
    {
        public string ItemId { get; set; }
        public string ItemTemplateName { get; set; }
        public string ItemName { get; set; }
        public int GridX { get; set; }
        public int GridY { get; set; }
        public List<ContainedItemData> ContainedItems { get; set; }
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
        public float RotZ { get; set; }
        public List<ContainedItemData> ContainedItems { get; set; }
    }

    [Serializable]
    public class WorkTaskSyncPacket
    {
        public bool IsRemove { get; set; }
        public string Duty { get; set; }
        public string Interaction { get; set; }
        public string TaskName { get; set; }
        public string TargetCoId { get; set; }
        public string TileShipRegId { get; set; }
        public int TileIndex { get; set; }
        public bool IsManual { get; set; }
    }

    public enum WorldPartAction
    {
        SpawnPlaceholder = 1,
        CancelPlaceholder = 2,
        SpawnPart = 3,
        DestroyPart = 4
    }

    [Serializable]
    public class WorldPartSyncPacket
    {
        public WorldPartAction Action { get; set; }
        public string PartId { get; set; }
        public string TemplateName { get; set; }
        public string ActionCoName { get; set; }
        public string InstallInteraction { get; set; }
        public string ShipRegId { get; set; }
        public float LocalX { get; set; }
        public float LocalY { get; set; }
        public float LocalZ { get; set; }
        public float RotZ { get; set; }
        public bool UpdateTiles { get; set; }
    }

    [Serializable]
    public class CrewVitalsPacket
    {
        public string CrewId { get; set; }
        public bool IsAlive { get; set; }
        public bool IsUnconscious { get; set; }
        public int AnimStateId { get; set; }
        public Dictionary<string, double> Conditions { get; set; }
    }

    [Serializable]
    public class NpcStateData
    {
        public string NpcId { get; set; }
        public string ShipRegId { get; set; }
        public float LocalX { get; set; }
        public float LocalY { get; set; }
        public float RotZ { get; set; }
        public int AnimStateId { get; set; }
        public bool IsAlive { get; set; }
        public bool IsUnconscious { get; set; }
    }

    [Serializable]
    public class NpcBatchStatePacket
    {
        public List<NpcStateData> Npcs { get; set; }
    }

    [Serializable]
    public class SaveTransferStartPacket
    {
        public string SaveName { get; set; }
        public long TotalBytes { get; set; }
        public int TotalChunks { get; set; }
        public string SaveInfoJson { get; set; }
    }

    [Serializable]
    public class SaveTransferChunkPacket
    {
        public int ChunkIndex { get; set; }
        public string DataBase64 { get; set; }
    }

    [Serializable]
    public class SaveTransferEndPacket
    {
        public string SaveName { get; set; }
        public long TotalBytes { get; set; }
    }

    [Serializable]
    public class SaveLoadedReadyPacket
    {
        public string PlayerName { get; set; }
    }
}
