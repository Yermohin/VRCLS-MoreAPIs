using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace VRCLS.UI.Views;

// Observe the existing WPF TSF manager. Only take over candidate rendering, never keyboard handling.
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class ImeCandidateMirror : IUiElementSink
{
    private readonly TextBox input;
    private readonly ItemsControl bar;
    private const int MaxVisible = 10;
    private readonly Candidate[] slots = new Candidate[MaxVisible];
    private readonly uint[] starts = new uint[4096];
    private readonly string?[] words = new string?[MaxVisible];
    private int selectedSlot = -1;
    private int visibleCount;
    private bool pending;

    internal sealed class Candidate(int number) : INotifyPropertyChanged
    {
        public int Number { get; } = number;
        public string? Word { get; private set; }
        public bool Selected { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Set(string? word, bool selected)
        {
            if (Word != word)
            {
                Word = word;
                PropertyChanged?.Invoke(this, new(nameof(Word)));
            }
            if (Selected != selected)
            {
                Selected = selected;
                PropertyChanged?.Invoke(this, new(nameof(Selected)));
            }
        }
    }
    private ISource? source;
    private IElementManager? manager;
    private uint cookie;
    private uint? current;

    internal ImeCandidateMirror(TextBox input, ItemsControl bar)
    {
        this.input = input;
        this.bar = bar;
        for (int i = 0; i < slots.Length; i++)
            slots[i] = new Candidate((i + 1) % 10);
        bar.ItemsSource = slots;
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
        QueuePage(0, -1);
    }

    // TSF may send End/Begin/Update in one keystroke. Keep just the latest
    // snapshot and update existing controls once, outside the COM callback.
    private void QueuePage(int count, int selected)
    {
        Array.Clear(words, count, words.Length - count);
        visibleCount = count;
        selectedSlot = selected;
        if (pending) return;
        pending = true;
        bar.Dispatcher.BeginInvoke(DispatcherPriority.Render, ApplyPage);
    }

    private void ApplyPage()
    {
        pending = false;
        for (int i = 0; i < slots.Length; i++)
            slots[i].Set(words[i], i == selectedSlot);
        bar.Visibility = visibleCount > 0 ? Visibility.Visible : Visibility.Collapsed;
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
            if (count == 0) { QueuePage(0, -1); return; }
            list.GetCurrentPage(out uint page);
            // Only the current and following page boundaries are needed.
            list.GetPageIndex(starts, Math.Min(count, (uint)starts.Length), out uint pages);
            if (pages == 0) page = 0;
            if (page >= starts.Length || (pages != 0 && page >= pages)) { Clear(); return; }
            uint first = pages == 0 ? 0 : starts[page];
            uint end = page + 1 < pages && page + 1 < starts.Length ? starts[page + 1] : count;
            if (first >= end || end > count) { Clear(); return; }
            if (list.GetSelection(out uint selected) != 0) selected = uint.MaxValue;
            int length = (int)Math.Min(end - first, MaxVisible);
            for (int i = 0; i < length; i++)
            {
                list.GetString(first + (uint)i, out string word);
                words[i] = word;
            }
            QueuePage(length, selected >= first && selected < end ? (int)(selected - first) : -1);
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
