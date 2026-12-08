using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ScreenshareHelper.Capture
{
    /// <summary>
    /// DXGI Desktop Duplication: the compositor hands out the monitor image as a GPU texture,
    /// only when something changed. Fast, no capture border, includes GPU-rendered content.
    /// Limitations: one monitor per capture (area is clipped to the monitor under its center),
    /// rotated monitors are not handled, may fail on some hybrid-GPU laptops.
    /// </summary>
    public sealed class DxgiScreenCapture : IScreenCapture
    {
        private ID3D11Device device;
        private ID3D11DeviceContext context;
        private IDXGIOutputDuplication duplication;
        private D3DRegionReader reader;
        private Rectangle outputBounds;

        public string Name => "DXGI Desktop Duplication";

        public bool Capture(Rectangle area, Bitmap target)
        {
            return Acquire(area) && reader.Read(area, outputBounds, target);
        }

        /// <summary>
        /// GPU path: no read-back, the caller renders <paramref name="frame"/> itself. Returns false if that is not possible
        /// (no part of the area is on the monitor); then <see cref="Capture"/> has to be used.
        /// </summary>
        internal bool CaptureGpu(Rectangle area, out GpuFrame frame, out bool changed)
        {
            frame = null;
            changed = false;
            var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
            if (duplication == null || !outputBounds.Contains(center))
                CreateDuplication(center);
            var visible = Rectangle.Intersect(area, outputBounds); // the part of the area on this monitor
            if (visible.IsEmpty)
                return false;

            if (Acquire(area) && reader.Frame != null)
            {
                changed = reader.TakeChange(area);
                frame = new GpuFrame(device, context, reader.Frame, new Rectangle(visible.Location - (Size)outputBounds.Location, visible.Size), visible.Location - (Size)area.Location);
            }
            return true;
        }

        /// <summary>Fetches the newest monitor frame into the reader. False if the duplication was lost (it is recreated on the next call).</summary>
        private bool Acquire(Rectangle area)
        {
            var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
            if (duplication == null || !outputBounds.Contains(center))
                CreateDuplication(center);

            var result = duplication.AcquireNextFrame(0, out var info, out IDXGIResource resource);
            if (result.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code)
                return true; // nothing new on screen, but the area might have changed

            if (result.Code == Vortice.DXGI.ResultCode.AccessLost.Code)
            {
                // desktop switch (UAC, lock screen), resolution change, ... -> recreate on next call
                ReleaseDuplication();
                return false;
            }
            result.CheckError();

            try
            {
                if (info.LastPresentTime != 0) // 0 = only the mouse moved
                {
                    using var texture = resource.QueryInterface<ID3D11Texture2D>();
                    var watched = new Rectangle(area.Location - (Size)outputBounds.Location, area.Size);
                    reader.StoreFrame(texture, GetChangedRegions(info), watched);
                }
            }
            finally
            {
                resource.Dispose();
                duplication.ReleaseFrame();
            }

            return true;
        }

        /// <summary>Monitor-local rectangles that changed since the last frame, or null if unknown (then copy everything).</summary>
        private List<Rectangle> GetChangedRegions(OutduplFrameInfo info)
        {
            if (info.TotalMetadataBufferSize == 0)
                return null;

            try
            {
                var regions = new List<Rectangle>();
                var moves = new OutduplMoveRect[64];
                var result = duplication.GetFrameMoveRects((uint)(moves.Length * Unsafe.SizeOf<OutduplMoveRect>()), moves, out uint moveBytes);
                if (result.Failure)
                    return null;
                for (int i = 0; i < moveBytes / Unsafe.SizeOf<OutduplMoveRect>(); i++)
                {
                    var d = moves[i].DestinationRect;
                    regions.Add(Rectangle.FromLTRB(d.Left, d.Top, d.Right, d.Bottom));
                }

                var dirty = new RawRect[256];
                result = duplication.GetFrameDirtyRects((uint)(dirty.Length * Unsafe.SizeOf<RawRect>()), dirty, out uint dirtyBytes);
                if (result.Failure)
                    return null;
                for (int i = 0; i < dirtyBytes / Unsafe.SizeOf<RawRect>(); i++)
                    regions.Add(Rectangle.FromLTRB(dirty[i].Left, dirty[i].Top, dirty[i].Right, dirty[i].Bottom));

                return regions;
            }
            catch (Exception)
            {
                return null; // buffer too small etc.: fall back to a full copy
            }
        }

        private void CreateDuplication(Point point)
        {
            ReleaseDuplication();

            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
            {
                using (adapter)
                {
                    for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                    {
                        using (output)
                        {
                            var r = output.Description.DesktopCoordinates;
                            var bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                            if (!bounds.Contains(point))
                                continue;

                            // the device has to live on the adapter that owns the output
                            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, null, out device, out context).CheckError();
                            using var output1 = output.QueryInterface<IDXGIOutput1>();
                            duplication = output1.DuplicateOutput(device);
                            outputBounds = bounds;
                            reader = new D3DRegionReader(device, context);
                            return;
                        }
                    }
                }
            }

            throw new InvalidOperationException($"No monitor found at {point}.");
        }

        private void ReleaseDuplication()
        {
            reader?.Dispose();
            duplication?.Dispose();
            context?.Dispose();
            device?.Dispose();
            reader = null;
            duplication = null;
            context = null;
            device = null;
        }

        public void Dispose() => ReleaseDuplication();
    }
}
