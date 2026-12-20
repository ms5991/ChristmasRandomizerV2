namespace ChristmasRandomizerV2.Core.Persistence
{
    public interface IStateStore
    {
        StateSnapshot Load();
        void Save(StateSnapshot state);
    }
}
