using HMUI;
using OctantPath.UI.Review;
using Zenject;

namespace OctantPath.UI
{
    // OctantPath のボタンの画面。左は接続、中央と右は振り返り
    internal class OctantPathFlowCoordinator : FlowCoordinator
    {
        private MainFlowCoordinator _mainFlowCoordinator;
        private ConnectionViewController _connectionView;
        private ReviewViewController _reviewView;
        private ReviewDetailViewController _reviewDetail;
        private ReviewModel _review;
        // 開いた元の画面の流れ（左のメニューならメイン、板の接続の文なら曲選択）。戻るとそこへ戻す
        private FlowCoordinator _parent;

        [Inject]
        public void Construct(MainFlowCoordinator mainFlowCoordinator, ConnectionViewController connectionView, ReviewViewController reviewView, ReviewDetailViewController reviewDetail, ReviewModel review)
        {
            _mainFlowCoordinator = mainFlowCoordinator;
            _connectionView = connectionView;
            _reviewView = reviewView;
            _reviewDetail = reviewDetail;
            _review = review;
        }

        public void Present()
        {
            if (isActivated)
            {
                return;
            }
            _parent = _mainFlowCoordinator.YoungestChildFlowCoordinatorOrSelf();
            _parent.PresentFlowCoordinator(this);
        }

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            if (firstActivation)
            {
                SetTitle("OctantPath");
                showBackButton = true;
            }
            if (addedToHierarchy)
            {
                _review.Reload();
                ProvideInitialViewControllers(_reviewView, _connectionView, _reviewDetail);
            }
        }

        protected override void BackButtonWasPressed(ViewController topViewController)
        {
            Close(null);
        }

        // 振り返りの「遊ぶ」: この画面を閉じ、曲選択でその曲を選んだ状態にする
        public void PlaySong(string hash, string characteristic, string difficulty)
        {
            var fromSongSelect = _parent is SoloFreePlayFlowCoordinator;
            Close(() =>
            {
                var ok = fromSongSelect ? SongSelect.Select(hash, characteristic, difficulty, null) : SongSelect.OpenFromMenu(hash, characteristic, difficulty);
                Plugin.Log.Info($"[review] play {hash}: {(ok ? "opened" : "could not open")} song select");
            });
        }

        // 閉じるときはいつも動きなし（すぐ閉じる）。動きつきだと、閉じる動きの途中で曲選択の開き直し（SongSelect.Reopen、動きなし）が走ったとき
        // 右の板が外れずに残った（推測）。戻ると遊ぶで閉じ方を分けない
        private void Close(System.Action finished)
        {
            (_parent ?? _mainFlowCoordinator).DismissFlowCoordinator(this, ViewController.AnimationDirection.Horizontal, finished, true);
            _parent = null;
        }
    }
}
