using UnityEngine;
using UnityEngine.EventSystems;

namespace OctantPath.UI
{
    // 指し棒を当てている間、押せる絵を少し大きくする（どれを指しているか分かるように）。
    // 大きくするのは target（絵を包む枠）で、枠の中の印（絞り込みの点など）も一緒に大きくなる。
    // localScale は並べ方（レイアウト）に効かないので、まわりの物は動かない
    internal sealed class HoverGrow : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private const float Grown = 1.25f;
        // 大きさの差を 1 秒で縮める割合。0.1 秒ほどでほぼ届く
        private const float Speed = 30f;

        private Transform _target;
        private float _wanted = 1f;
        private float _now = 1f;

        public static void Attach(Component icon, Transform target)
        {
            if (icon == null || target == null || icon.GetComponent<HoverGrow>() != null)
            {
                return;
            }
            icon.gameObject.AddComponent<HoverGrow>()._target = target;
        }

        public void OnPointerEnter(PointerEventData eventData) => _wanted = Grown;

        public void OnPointerExit(PointerEventData eventData) => _wanted = 1f;

        // 板を隠したときは指し棒が離れたことが届かないので、元の大きさに戻しておく
        private void OnDisable()
        {
            _wanted = 1f;
            Set(1f);
        }

        private void Update()
        {
            if (Mathf.Approximately(_now, _wanted))
            {
                return;
            }
            var next = Mathf.Lerp(_now, _wanted, 1f - Mathf.Exp(-Speed * Time.unscaledDeltaTime));
            Set(Mathf.Abs(next - _wanted) < 0.002f ? _wanted : next);
        }

        private void Set(float scale)
        {
            _now = scale;
            if (_target != null)
            {
                _target.localScale = new Vector3(scale, scale, 1f);
            }
        }
    }
}
