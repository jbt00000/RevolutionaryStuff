using RevolutionaryStuff.Data.JsonStore.Store;


namespace RevolutionaryStuff.Data.JsonStore.Entities;

public interface IJsonEntityPreSaveContext
{
    IJsonEntityContainer Container { get; }

}
