using NetAssist.Models;

namespace NetAssist.Services;

/// <summary>配置持久化契约。实现不得把异常抛给调用方。</summary>
public interface IConfigStore
{
    AppConfig Load();

    void Save(AppConfig config);
}
