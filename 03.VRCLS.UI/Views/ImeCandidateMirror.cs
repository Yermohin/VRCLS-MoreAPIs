using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace VRCLS.UI.Views;

// Observe the existing WPF TSF manager. Only take over candidate rendering, never keyboard handling.
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class ImeCandidateMirror : IUiElementSink
{
    private readonly TextBox input;
    private readonly TextBlock bar;
    private ISource? source;
    private IElementManager? manager;
    private uint cookie;
    private uint? current;

    internal ImeCandidateMirror(TextBox input, TextBlock bar)
    {
        this.input = input;
        this.bar = bar;
        input.GotKeyboardFocus += (_, _) => input.Dispatcher.BeginInvoke(DispatcherPriority.Input, Attach);
        input.LostKeyboardFocus += (_, _) => Detach();
        input.Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        if (!input.IsKeyboardFocused || source != null) return;
        try
        {
            if (TF_GetThreadMgr(out var thread) < 0 || thread is not ISource events ||
                thread is not IElementManager elements) return;
            var iid = typeof(IUiElementSink).GUID;
            events.AdviseSink(ref iid, this, out cookie);
            manager = elements;
            source = events;
        }
        catch (COMException) { /* Candidate mirroring is optional. */ }
    }

    private void Detach()
    {
        var events = source;
        source = null;
        manager = null;
        Clear();
        try { events?.UnadviseSink(cookie); }
        catch (COMException) { }
    }

    private void Clear()
    {
        current = null;
        bar.Inlines.Clear();
        bar.Visibility = Visibility.Collapsed;
    }

    public void BeginUIElement(uint id, out int show)
    {
        show = 1;
        UpdateUIElement(id);
        // Microsoft Pinyin starts with an empty list and only sends updates in UI-less mode.
        if (current == id) show = 0;
    }

    public void EndUIElement(uint id)
    {
        if (current == id) Clear();
    }

    public void UpdateUIElement(uint id)
    {
        try
        {
            if (manager == null || !input.IsKeyboardFocused) return;
            if (System.Windows.Input.InputLanguageManager.Current.CurrentInputLanguage.Name != "zh-CN") return;
            manager.GetUIElement(id, out var element);
            if (element is not ICandidateList list) return;
            current = id;
            list.GetCount(out uint count);
            if (count == 0) { bar.Visibility = Visibility.Collapsed; return; }
            list.GetCurrentPage(out uint page);
            // Only the current and following page boundaries are needed.
            var starts = new uint[Math.Min(count, 4096u)];
            list.GetPageIndex(starts, (uint)starts.Length, out uint pages);
            if (pages == 0) page = 0;
            if (page >= starts.Length || (pages != 0 && page >= pages)) { Clear(); return; }
            uint first = starts[page];
            uint end = page + 1 < pages && page + 1 < starts.Length ? starts[page + 1] : count;
            if (first >= end || end > count) { Clear(); return; }
            if (list.GetSelection(out uint selected) != 0) selected = uint.MaxValue;
            bar.Inlines.Clear();
            for (uint i = first; i < end && i - first < 10; i++)
            {
                list.GetString(i, out string word);
                var run = new Run($"{(i - first + 1) % 10}.\u00a0{word}   ");
                if (i == selected) run.Foreground = Brushes.Aquamarine;
                bar.Inlines.Add(run);
            }
            bar.Visibility = Visibility.Visible;
        }
        catch (COMException)
        {
            if (current == id) Clear();
        }
    }

    [DllImport("msctf.dll")]
    private static extern int TF_GetThreadMgr([MarshalAs(UnmanagedType.IUnknown)] out object thread);

    [ComImport, Guid("4ea48a35-60ae-446f-8fd6-e6a8d82459f7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISource
    {
        void AdviseSink(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] object sink, out uint cookie);
        void UnadviseSink(uint cookie);
    }

    [ComImport, Guid("ea1ea135-19df-11d7-a6d2-00065b84435c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IElementManager
    {
        void BeginUIElement(IntPtr element, ref int show, out uint id);
        void UpdateUIElement(uint id);
        void EndUIElement(uint id);
        void GetUIElement(uint id, [MarshalAs(UnmanagedType.IUnknown)] out object element);
    }

    // Flatten ITfUIElement's four methods before the ITfCandidateListUIElement slots.
    [ComImport, Guid("ea1ea138-19df-11d7-a6d2-00065b84435c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICandidateList
    {
        void GetDescription([MarshalAs(UnmanagedType.BStr)] out string description);
        void GetGuid(out Guid guid);
        void Show(int show);
        void IsShown(out int shown);
        void GetUpdatedFlags(out uint flags);
        void GetDocumentMgr(out IntPtr document);
        void GetCount(out uint count);
        [PreserveSig] int GetSelection(out uint selection);
        void GetString(uint index, [MarshalAs(UnmanagedType.BStr)] out string word);
        void GetPageIndex([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] uint[] starts,
                          uint size, out uint pages);
        void SetPageIndex(IntPtr starts, uint size);
        void GetCurrentPage(out uint page);
    }
}

[ComVisible(true), Guid("ea1ea136-19df-11d7-a6d2-00065b84435c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUiElementSink
{
    void BeginUIElement(uint id, out int show);
    void UpdateUIElement(uint id);
    void EndUIElement(uint id);
}
