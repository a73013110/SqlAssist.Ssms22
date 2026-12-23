using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Notifications;
using SqlAssist.Core.Preview;
using SqlAssist.Ssms22.Completion;
using SqlAssist.Ssms22.Connections;
using SqlAssist.Ssms22.Editor;

namespace SqlAssist.Ssms22.Preview;

/// <summary>向右鍵按下時，清單的選取準備好了沒有。</summary>
internal enum PreviewExpandReadiness
{
    /// <summary>不是自己的清單，或這一項沒有東西可畫；按鍵照常往下走。</summary>
    Unavailable,

    /// <summary>還在背景對帳：先吞鍵，驗證成功後由 <see cref="SqlPreviewSelection.Settled"/> 補展開。</summary>
    Pending,

    Ready
}

/// <summary>
/// 建議清單目前選到誰：跟著哪一份清單、對帳驗證過的主體，與它所屬的中繼資料服務。
/// </summary>
/// <remarks>
/// 只是記帳，不代表畫面：清單開著時畫面上可能是指名打開或釘住的另一個物件，那由
/// <see cref="SqlStructurePreview"/> 管。平台的事件可能亂序、延遲、來自背景執行緒，所以這裡從不
/// 相信事件帶來的項目，一律到背景問平台最新的模型，問到了才用 <see cref="Settled"/> 說出來。
/// 三個事件都在 UI 執行緒上發。
/// </remarks>
internal sealed class SqlPreviewSelection : IDisposable
{
    private readonly IWpfTextView _view;
    private readonly Func<bool> _isPointerOverPreview;

    /// <summary>broker 最近觸發的清單；還不確定是不是自己的。</summary>
    private IAsyncCompletionSession? _observedSession;

    /// <summary>確定是自己的清單。</summary>
    private IAsyncCompletionSession? _session;

    /// <summary>最新一輪對帳；換一輪就取消上一輪。</summary>
    private CancellationTokenSource? _refresh;

    /// <summary>對帳確認過目前這一項畫得出東西；向右鍵靠它決定要不要吞掉按鍵。</summary>
    private bool _isSettledWithContent;

    private bool _isPending;

    /// <summary>還在背景對帳時收到向右鍵，驗證成功後替使用者完成展開。</summary>
    private bool _expandWhenSettled;

    private bool _inputTrackingAttached;
    private bool _closed;

    /// <param name="isPointerOverPreview">滑鼠在預覽視窗上：那一下不是在點清單。</param>
    public SqlPreviewSelection(IWpfTextView view, Func<bool> isPointerOverPreview)
    {
        _view = view;
        _isPointerOverPreview = isPointerOverPreview;
    }

    /// <summary>選取可能換人了，或清單放掉了；等著舊選取的倒數要跟著取消。</summary>
    public event Action? Changing;

    /// <summary>對帳完成，<see cref="Subject"/> 是平台真正選到的那一項；引數是等待期間按過向右鍵。</summary>
    public event Action<bool>? Settled;

    /// <summary>放下了目前跟著的清單。</summary>
    public event Action<PreviewSignal>? Released;

    /// <summary>驗證過的主體；沒有清單、或這一項沒有東西可畫時為 null。</summary>
    public SqlPreviewSubject? Subject { get; private set; }

    /// <summary><see cref="Subject"/> 所屬的中繼資料服務。</summary>
    public SqlMetadataService? Service { get; private set; }

    /// <summary>清單套用的範圍；使用者繼續打字時跟著長。清單不在時為 null。</summary>
    public ITrackingSpan? Anchor => _session is { IsDismissed: false } session ? session.ApplicableToSpan : null;

    /// <summary>
    /// 記住 broker 最近觸發的清單，但尚不取得 ownership。
    /// </summary>
    /// <remarks>
    /// CompletionTriggered 也會為其他來源發出；只記候選可讓過期的 SqlAssist
    /// description callback 被拒絕，又不會把原生 session 誤認成自己的生命週期。
    /// </remarks>
    public void Observe(IAsyncCompletionSession session)
    {
        if (_closed || session is null || session.IsDismissed)
        {
            return;
        }

        OnUIThread(() =>
        {
            if (_session is { } current && !ReferenceEquals(current, session))
            {
                Release(PreviewSignal.SessionStarted);
            }

            SetObserved(session);
        });
    }

    /// <summary>建議來源參與 session 時就先確認 ownership，不等延後載入的 description。</summary>
    public void Own(IAsyncCompletionSession session, SqlMetadataService metadataService)
    {
        if (_closed ||
            session is null ||
            session.IsDismissed ||
            !ReferenceEquals(session.TextView, _view))
        {
            return;
        }

        OnUIThread(() =>
        {
            if (_closed || session.IsDismissed)
            {
                return;
            }

            // Context 可能在資料庫查詢後才完成；舊 session 不得覆寫後來已觀察到的清單。
            if ((_observedSession is not null && !ReferenceEquals(_observedSession, session)) ||
                (_session is not null && !ReferenceEquals(_session, session)))
            {
                return;
            }

            SetObserved(session);
            Track(session);
            if (ReferenceEquals(_session, session))
            {
                Service = metadataService;
                // Context 尚在完成中也沒關係：背景 GetComputedItems 會等待 model，UI 不阻塞。
                BeginReconcile(session, cancelExpandIntent: false);
            }
        });
    }

    /// <summary>
    /// 處理向右鍵的展開意圖；選取仍在背景對帳時先吞鍵，驗證成功後再展開。
    /// </summary>
    public PreviewExpandReadiness RequestExpand(IAsyncCompletionSession? session)
    {
        if (session is not { IsDismissed: false } || !ReferenceEquals(_session, session))
        {
            return PreviewExpandReadiness.Unavailable;
        }

        if (_isSettledWithContent)
        {
            return PreviewExpandReadiness.Ready;
        }

        if (!_isPending)
        {
            return PreviewExpandReadiness.Unavailable;
        }

        _expandWhenSettled = true;
        QueueRefresh(session);
        return PreviewExpandReadiness.Pending;
    }

    /// <summary>放棄還在等對帳的展開意圖；沒有在等時回傳 false。</summary>
    public bool CancelExpandIntent()
    {
        var wasWaiting = _expandWhenSettled;
        _expandWhenSettled = false;
        return wasWaiting;
    }

    /// <summary>清單選取即將由鍵盤或滑鼠改變時，先讓舊物件失效，避免右鍵讀到上一項。</summary>
    public void Invalidate(IAsyncCompletionSession? session)
    {
        if (session is null)
        {
            return;
        }

        OnUIThread(() => BeginReconcile(session, cancelExpandIntent: true));
    }

    /// <summary>文字變了：等平台更新篩選後再到背景讀最新選取；沒有清單時什麼都不做。</summary>
    /// <remarks>涵蓋輸入、Backspace、貼上與復原。</remarks>
    public void InvalidateCurrent() => Invalidate(_session);

    /// <summary>編輯器關了：放開清單並停掉背景對帳。</summary>
    public void Dispose()
    {
        _closed = true;
        Release(PreviewSignal.SessionEnded);
        SetObserved(null);
    }

    /// <summary>只有 SqlAssist item 的 callback 才會走到這裡並正式接管 session。</summary>
    /// <remarks>
    /// 接管的只是選取的記帳。畫面上若是指名打開或釘住的預覽，它照自己的規則留著：
    /// 在那個名稱上按 Ctrl+空白鍵叫出清單，不該把使用者正在看的東西收掉。
    /// </remarks>
    private void Track(IAsyncCompletionSession session)
    {
        if (_closed || session is null || session.IsDismissed || ReferenceEquals(_session, session))
        {
            return;
        }

        Release(PreviewSignal.SessionStarted);

        if (_observedSession is { } observed)
        {
            observed.Dismissed -= OnObservedSessionEnded;
        }

        _session = session;
        _observedSession = session;
        Reset();
        session.Dismissed += OnSessionEnded;
        session.ItemCommitted += OnSessionItemCommitted;
        session.ItemsUpdated += OnSessionItemsUpdated;
        AttachInputTracking();
    }

    /// <summary>放下目前跟著的清單；清單上展開的預覽跟著收，指名與釘住的照自己的規則。</summary>
    private void Release(PreviewSignal signal)
    {
        if (_session is not { } session)
        {
            return;
        }

        session.Dismissed -= OnSessionEnded;
        session.ItemCommitted -= OnSessionItemCommitted;
        session.ItemsUpdated -= OnSessionItemsUpdated;
        _session = null;
        if (ReferenceEquals(_observedSession, session))
        {
            _observedSession = null;
        }

        Reset();
        DetachInputTracking();
        Released?.Invoke(signal);
    }

    /// <summary>忘掉清單上的選取與所有跟著它的背景工作。</summary>
    private void Reset()
    {
        Changing?.Invoke();
        _refresh?.Cancel();
        _refresh = null;
        Subject = null;
        Service = null;
        _isSettledWithContent = false;
        _isPending = false;
        _expandWhenSettled = false;
    }

    private void OnSessionItemCommitted(object sender, EventArgs eventArgs) =>
        EndSession(sender as IAsyncCompletionSession);

    private void OnSessionEnded(object sender, EventArgs eventArgs) =>
        EndSession(sender as IAsyncCompletionSession);

    private void OnSessionItemsUpdated(object sender, ComputedCompletionItemsEventArgs eventArgs)
    {
        if (sender is not IAsyncCompletionSession session)
        {
            return;
        }

        // 事件從 ThreadPool 發出，eventArgs 可能已落後於剛發生的方向鍵操作。
        // 不直接套用它攜帶的項目，只把它當成「平台已完成一輪計算」並重新對帳 recent model。
        OnUIThread(() => BeginReconcile(session, cancelExpandIntent: false));
    }

    private void OnObservedSessionEnded(object sender, EventArgs eventArgs)
    {
        if (sender is not IAsyncCompletionSession expected)
        {
            return;
        }

        OnUIThread(() =>
        {
            if (ReferenceEquals(_observedSession, expected) && !ReferenceEquals(_session, expected))
            {
                expected.Dismissed -= OnObservedSessionEnded;
                _observedSession = null;
            }
        });
    }

    private void EndSession(IAsyncCompletionSession? expectedSession)
    {
        OnUIThread(() =>
        {
            if (_session is not { } session ||
                expectedSession is not null && !ReferenceEquals(session, expectedSession))
            {
                return;
            }

            Release(PreviewSignal.SessionEnded);
        });
    }

    /// <summary>平台要求某項說明時，重新對帳 completion recent model 的實際選取。</summary>
    /// <remarks>
    /// Description callback 可能延遲或亂序，不能直接相信它帶來的 item；只用它確認
    /// metadata service 與 session，再由背景讀取平台最新模型。
    /// </remarks>
    public void Reconcile(
        IAsyncCompletionSession session,
        SqlMetadataService metadataService)
    {
        if (_closed)
        {
            return;
        }

        OnUIThread(() =>
        {
            if (session.IsDismissed || !ReferenceEquals(_session, session))
            {
                return;
            }

            // Description callback 可能在非同步等待後才回來；舊 session 不得接管新清單。
            if (_observedSession is not null && !ReferenceEquals(_observedSession, session))
            {
                return;
            }

            Service = metadataService;
            BeginReconcile(session, cancelExpandIntent: false);
        });
    }

    /// <summary>只套用已由 recent model 驗證過的項目；必須在 UI 執行緒。</summary>
    private void ApplyVerified(
        IAsyncCompletionSession session,
        SqlPreviewSubject? subject,
        SqlMetadataService service)
    {
        if (_closed || session.IsDismissed || !ReferenceEquals(_session, session))
        {
            return;
        }

        var expandRequested = _expandWhenSettled;
        _isPending = false;
        _expandWhenSettled = false;
        _isSettledWithContent = subject is not null;

        // 平台一次換選取會通知好幾輪，多數輪次解析出來的是同一個東西；
        // 同一個就留著原本那一份，畫面才認得出「已經是它了」而不重畫。
        if (!SqlPreviewSubject.IsSame(Subject, subject) || !ReferenceEquals(Service, service))
        {
            Subject = subject;
            Service = service;
        }

        Settled?.Invoke(expandRequested);
    }

    private void SetObserved(IAsyncCompletionSession? session)
    {
        if (ReferenceEquals(_observedSession, session))
        {
            return;
        }

        if (_observedSession is { } previous && !ReferenceEquals(previous, _session))
        {
            previous.Dismissed -= OnObservedSessionEnded;
        }

        _observedSession = session;
        if (session is not null && !ReferenceEquals(session, _session))
        {
            session.Dismissed += OnObservedSessionEnded;
        }
    }

    /// <summary>
    /// 選取可能換人了：讓「右鍵立刻展開」失效，並到背景去問平台真正選到誰。
    /// </summary>
    /// <remarks>
    /// 刻意不動 <see cref="Subject"/>、查詢節流與載入工作，也不碰畫面。平台換一次選取
    /// 會從方向鍵命令、說明 callback 與 <c>ItemsUpdated</c> 分別通知一次；只要其中一條
    /// 先把畫面清成「正在取得目前建議項目…」，另外兩條就會讓同一個物件再重畫一次——
    /// 使用者看到的是每按一次方向鍵閃一下，而且剛送出的查詢會被取消再送一次。
    /// 該不該換內容留給 <see cref="ApplyVerified"/>，只有它知道新舊是不是同一個。
    ///
    /// 舊物件留在畫面上不會被誤用：這裡把 <see cref="_isSettledWithContent"/> 壓成
    /// false，向右鍵因此走「等對帳完成再展開」那條路，不會拿上一項展開。
    /// </remarks>
    private void BeginReconcile(IAsyncCompletionSession session, bool cancelExpandIntent)
    {
        if (!ReferenceEquals(_session, session) || session.IsDismissed)
        {
            return;
        }

        if (cancelExpandIntent)
        {
            _expandWhenSettled = false;
        }

        _isSettledWithContent = false;
        _isPending = true;

        // 「停夠久才自動展開」的倒數前提是使用者停在同一項上，換了就重新起算——
        // 不取消的話，倒數會在對帳完成前到期，於是展開的是上一項。
        Changing?.Invoke();

        QueueRefresh(session);
    }

    /// <summary>對帳結果確定沒有東西可畫。</summary>
    private void ApplyNothing(IAsyncCompletionSession session)
    {
        if (!ReferenceEquals(_session, session))
        {
            return;
        }

        Changing?.Invoke();
        Subject = null;
        _isSettledWithContent = false;
        _isPending = false;
        _expandWhenSettled = false;
        Settled?.Invoke(false);
    }

    /// <summary>
    /// 等平台先處理完這次鍵盤／滑鼠輸入，再從背景取得最新選取。
    /// </summary>
    /// <remarks>
    /// <see cref="IAsyncCompletionSession.GetComputedItems"/> 可能等待正在執行的篩選，
    /// 絕不能放在按鍵的 UI 執行緒。背景等待同時補足 ItemsUpdated 不會為單純上下移動
    /// 觸發的缺口，也讓「點回同一項」不會永遠停在失效狀態。
    /// 新的一輪會取消舊的一輪，所以只認最新那一份 <see cref="_refresh"/>。
    /// </remarks>
    private void QueueRefresh(IAsyncCompletionSession session)
    {
        _refresh?.Cancel();
        var source = new CancellationTokenSource();
        _refresh = source;

        _view.VisualElement.Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (!IsCurrentRefresh(session, source))
                {
                    if (ReferenceEquals(_refresh, source))
                    {
                        _refresh = null;
                    }

                    source.Dispose();
                    return;
                }

                SqlAssistPlatformGuard.Begin(
                    NotificationCatalog.RefreshingPreviewSelection,
                    () => RefreshAsync(session, source),
                    NotificationKind.Preview, NotificationOrigin.Typing, NotificationLevel.Debug,
                    ActiveSqlEditor.GetDocumentName(_view));
            }));
    }

    private bool IsCurrentRefresh(IAsyncCompletionSession session, CancellationTokenSource source) =>
        !source.IsCancellationRequested &&
        ReferenceEquals(_refresh, source) &&
        ReferenceEquals(_session, session) &&
        !session.IsDismissed;

    private async Task RefreshAsync(
        IAsyncCompletionSession session,
        CancellationTokenSource source)
    {
        try
        {
            var computed = await Task.Run(
                    () => session.GetComputedItems(source.Token),
                    source.Token)
                .ConfigureAwait(false);

            await _view.VisualElement.Dispatcher.InvokeAsync(
                () =>
                {
                    if (!IsCurrentRefresh(session, source))
                    {
                        return;
                    }

                    // 先解除目前工作，再套用結果；套用途中放掉清單時不會反向取消自己。
                    _refresh = null;

                    var selected = computed.SelectedItem;
                    if (selected is not null &&
                        selected.Properties.TryGetProperty<SqlSuggestion>(
                            SqlAsyncCompletionSource.SuggestionKey,
                            out var suggestion) &&
                        Service is { } metadataService)
                    {
                        // 只有此處同時驗證過 source 與 recent model，才可更新選取。
                        ApplyVerified(
                            session,
                            SqlSuggestionTarget.Describe(
                                suggestion,
                                SqlAsyncCompletionSource.StatementCandidatesOf(session)),
                            metadataService);
                    }
                    else
                    {
                        ApplyNothing(session);
                    }
                },
                DispatcherPriority.Normal);
        }
        finally
        {
            var dispatcher = _view.VisualElement.Dispatcher;
            if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                await dispatcher.InvokeAsync(
                    () =>
                    {
                        if (ReferenceEquals(_refresh, source))
                        {
                            _refresh = null;
                        }
                    },
                    DispatcherPriority.Normal);
            }

            source.Dispose();
        }
    }

    private void OnUIThread(Action work) => TextViewDispatch.OnUIThread(_view, "追蹤建議清單的選取", work);

    private void AttachInputTracking()
    {
        if (_inputTrackingAttached)
        {
            return;
        }

        _inputTrackingAttached = true;
        InputManager.Current.PreProcessInput += OnPreProcessInput;
    }

    private void DetachInputTracking()
    {
        if (!_inputTrackingAttached)
        {
            return;
        }

        _inputTrackingAttached = false;
        InputManager.Current.PreProcessInput -= OnPreProcessInput;
    }

    private void OnPreProcessInput(object sender, PreProcessInputEventArgs eventArgs)
    {
        if (eventArgs.StagingItem.Input is not MouseButtonEventArgs mouse ||
            mouse.ButtonState != MouseButtonState.Pressed ||
            !_view.IsMouseOverViewOrAdornments ||
            _isPointerOverPreview() ||
            _session is not { } session)
        {
            return;
        }

        SqlAssistPlatformGuard.Run(
            "滑鼠切換建議項目",
            () => BeginReconcile(session, cancelExpandIntent: true));
    }
}
