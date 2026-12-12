# RevolutionaryStuff

This is a utility library created by Jason Thomas.  

I've used these types of libraries since .NET 1.0 beta 1.0, but finally got off my ass and decided to publish to a GIT repository and make it available via a nuget package.  

**Use at your own risk!  Don't expect any support!  Don't expect me to accept any syncs!**

That said... a couple of projects I've been part of for at least 2 different companies use these libraries, so I'm going to do my best to keep things stable. And in 2019, well perhaps mid-2019, I may be open to pull requests.  It's now 2020... If you want to pull, I'll try and keep an eye open.

## GitHub Actions build

The [Build workflow](.github/workflows/build.yml) currently restores and builds the Release solution on Windows. After restore, it writes `appsettings.builder.json` to every solution project directory and logs the workspace file list before building.

To release the packages, go to **Actions > Build > Run workflow**, select the default branch, and leave **Publish to NuGet.org after a successful build** enabled. The publish job uses the NuGet.org Trusted Publishing policy for `build.yml` to push the packages from that run. Versions already on NuGet.org are skipped, not overwritten. The Windows-only MAUI package is excluded so it cannot replace the published multi-platform MAUI package. The legacy `RevolutionaryStuff.SqlServer` package is built but not published because it belongs to a different NuGet owner.
