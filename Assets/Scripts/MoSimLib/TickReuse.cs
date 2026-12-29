namespace MoSimLib
{
    /// <summary>Stores a fresh value for reuse on the immediately following simulation tick.</summary>
    /// <remarks>The caller supplies a monotonic tick counter and validates any query-specific state.
    /// Store only freshly evaluated values. Reading a value never extends its lifetime.</remarks>
    public struct TickReuse<T>
    {
        private T _value;
        private uint _tick;
        private bool _valid;

        public void Store(uint tick, T value)
        {
            _tick = tick;
            _value = value;
            _valid = true;
        }

        public bool TryReuse(uint tick, out T value)
        {
            if (_valid && unchecked(tick - _tick) == 1u)
            {
                value = _value;
                return true;
            }
            value = default;
            return false;
        }

        public void Invalidate()
        {
            if (!_valid) return;
            _valid = false;
            _value = default;
        }
    }
}
