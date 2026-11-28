using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using HarmonyLib;
using Core;
using KSA;

namespace KsaDlss;

// Each model appends instances from a vehicle contiguously. Preserve the original draw
// slots (including zero-count entries), since the material shaders index by gl_DrawID.
internal static class VesselBatches
{
    private readonly record struct Slice(int Start, int Count);
    private static readonly Dictionary<Vehicle, double4x4> poses = new();
    private static readonly Dictionary<object, int> before = new();
    private static readonly Dictionary<(Vehicle, object), Slice> ranges = new();
    private static readonly List<VkDrawIndexedIndirectCommand> commands = new();
    private static readonly Dictionary<Vehicle, (int Start, int Dynamic, int End)> spans = new();
    private static readonly AccessTools.FieldRef<Renderer,int> syncSlot =
        AccessTools.FieldRefAccess<Renderer,int>("_syncObjectsIndex");
    private static bool multiple;
    private static ulong captured = ulong.MaxValue;
    private static BufferEx[] buffers = [];
    private static int[] capacities = [];

    internal static void Install(Harmony patches) =>
        patches.Patch(AccessTools.Method(typeof(PartTree), nameof(PartTree.UpdateRenderData)),
            prefix: new HarmonyMethod(typeof(VesselBatches), nameof(Begin)) { priority = Priority.Last },
            postfix: new HarmonyMethod(typeof(VesselBatches), nameof(End)));

    internal static bool TryGetPose(Vehicle owner, out double4x4 pose)
    {
        pose = default;
        return captured == Program.FrameNumber && poses.TryGetValue(owner, out pose);
    }

    private static void Begin(PartTree __instance, IViewport viewport, in double4x4 matrixAsmb2Ego, out bool __state)
    {
        __state = false;
        if (viewport != Program.MainViewport || Program.EditorFlag || __instance.OwningVehicle is not { } owner) return;
        if (captured != Program.FrameNumber)
        {
            captured = Program.FrameNumber;
            ranges.Clear();
            poses.Clear();
            int count = 0;
            foreach (var ship in Program.VehiclesInFrame)
                if (ship is not KittenEva && ship.IsLargeEnoughToRender(viewport.GetCamera()) && ++count == 2) break;
            multiple = count > 1;
        }
        poses[owner] = matrixAsmb2Ego;
        if (!multiple) return;
        __state = true;
        before.Clear();
        foreach (var m in PartModel.Instances)
            if (m.ViewportDataLookup.TryGetValue(viewport.Id, out var v)) before[m] = v.InstanceList.Count;
        foreach (var m in PartModelDynamic.Instances)
            if (m.ViewportDataLookup.TryGetValue(viewport.Id, out var v)) before[m] = v.InstanceList.Count;
    }

    private static void End(PartTree __instance, IViewport viewport, bool __state)
    {
        if (!__state) return;
        foreach (var m in PartModel.Instances)
            if (m.ViewportDataLookup.TryGetValue(viewport.Id, out var v)) Save(m, v.InstanceList.Count);
        foreach (var m in PartModelDynamic.Instances)
            if (m.ViewportDataLookup.TryGetValue(viewport.Id, out var v)) Save(m, v.InstanceList.Count);

        void Save(object model, int end)
        {
            int start = before.GetValueOrDefault(model);
            if (end > start) ranges[(__instance.OwningVehicle!, model)] = new Slice(start, end - start);
        }
    }

    internal static void Prepare(List<Vehicle> owners, IViewport view)
    {
        commands.Clear();
        spans.Clear();
        if (captured != Program.FrameNumber) return;
        foreach (var owner in owners)
        {
            int start = commands.Count, baseInstance = 0;
            bool any = false;
            foreach (var m in PartModel.Instances)
                if (m.ViewportDataLookup.TryGetValue(view.Id, out var v) && v.InstanceList.Count > 0)
                    Append(m, v.InstanceList.Count, m.Template.Mesh!.Value!.DeviceMeshInterleaved);
            int dynamicStart = commands.Count;
            baseInstance = 0;
            foreach (var m in PartModelDynamic.Instances)
                if (m.ViewportDataLookup.TryGetValue(view.Id, out var v) && v.InstanceList.Count > 0)
                    Append(m, v.InstanceList.Count, m.Template.Mesh!.Value!.DeviceMeshInterleaved);
            if (any) spans[owner] = (start, dynamicStart, commands.Count);

            void Append(object model, int count, DeviceMeshInterleaved mesh)
            {
                var slice = ranges.GetValueOrDefault((owner, model));
                commands.Add(new VkDrawIndexedIndirectCommand {
                    FirstIndex = (int)(mesh.IndicesOffset / mesh.IndicesStride), IndexCount = mesh.IndexCount,
                    VertexOffset = (int)(mesh.VerticesOffset / mesh.VertexStride),
                    FirstInstance = baseInstance + slice.Start, InstanceCount = slice.Count
                });
                any |= slice.Count != 0;
                baseInstance += count;
            }
        }
        if (spans.Count == 0) return;
        var renderer = Program.GetRenderer();
        // TryAcquireNextFrame already waited for this submission slot before recording.
        int frame = syncSlot(renderer);
        if (buffers.Length == 0) {
            buffers = new BufferEx[renderer.MaxFramesInFlight];
            capacities = new int[buffers.Length];
        }
        int bytes = checked(commands.Count * Marshal.SizeOf<VkDrawIndexedIndirectCommand>());
        if (capacities[frame] < bytes)
        {
            if (capacities[frame] != 0) buffers[frame].Dispose();
            capacities[frame] = 0;
            buffers[frame] = renderer.Allocator.CreateBuffer(new BufferEx.CreateInfo {
                Name = "KsaDlss vessel draws", BufferSize = ByteSize.Of(bytes), BufferUsage = VkBufferUsageFlags.IndirectBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit });
            capacities[frame] = bytes;
        }
        var mapped = buffers[frame].Map();
        CollectionsMarshal.AsSpan(commands).CopyTo(mapped.AsSpan<VkDrawIndexedIndirectCommand>());
        mapped.Unmap();
    }

    internal static bool HasDraws(Vehicle owner) => spans.ContainsKey(owner);

    internal static void Draw(CommandBuffer cmd, Vehicle owner, IViewport view, int frame)
    {
        var (start, dynamicStart, end) = spans[owner];
        var layout = PartModelRenderer.PrePassData.PipelineLayout;
        cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 0,
            [GlobalShaderBindings.DescriptorSet(view.ShaderSlot), Program.Instance.TextureSystem.DescriptorSet], default);
        Program.SetViewport(cmd);
        DeviceMeshInterleaved.Shared.BindBuffers(cmd);
        if (dynamicStart > start)
        {
            var d = PartModel.Shared.ViewportData.Get(view);
            DrawRange(PartModelRenderer.PrePassData.Pipeline, d.PerDrawDescriptorSets[frame], d.PerInstanceDescriptorSets[frame], start, dynamicStart);
        }
        if (end > dynamicStart)
        {
            var d = PartModelDynamic.Shared.ViewportData.Get(view);
            DrawRange(PartModelRenderer.PrePassData.PipelineDynamic, d.PerDrawDescriptorSets[frame], d.PerInstanceDescriptorSets[frame], dynamicStart, end);
        }
        void DrawRange(VkPipeline pipe, VkDescriptorSet draws, VkDescriptorSet instances, int first, int last)
        {
            cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipe);
            cmd.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 2, [draws, instances], default);
            int stride = Marshal.SizeOf<VkDrawIndexedIndirectCommand>();
            cmd.DrawIndexedIndirect(buffers[syncSlot(Program.GetRenderer())].VkBuffer, ByteSize.Of(first * stride), last - first, ByteSize.Of(stride));
        }
    }

    internal static void Release()
    {
        for (int i = 0; i < buffers.Length; i++) if (capacities[i] != 0) buffers[i].Dispose();
        buffers = []; capacities = []; spans.Clear();
    }
}
