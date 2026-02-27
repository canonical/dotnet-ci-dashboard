# .NET CI Dashboard

A Blazor Server dashboard that displays the build status of various .NET continuous integration projects. Features a home page with available CI dashboards and detailed build monitoring for the .NET VMR daily builds across multiple Ubuntu versions and .NET releases.

## Features

- 🏠 Home page with links to available CI dashboards
- 📊 Matrix view of builds (Ubuntu versions × .NET versions)
- ✅ Real-time build status (Success, Failure, In Progress, etc.)
- ⏱️ Build duration tracking
- 🔗 Direct links to GitHub Actions logs
- 📦 Artifact download links for completed builds
- 🔄 Manual refresh capability
- 🎯 Step-level status reporting (tracks actual build step, not just job status)
- 🎨 Ubuntu/Canonical design system (colors, fonts, styling)

## Configuration

### GitHub Personal Access Token (Recommended)

To avoid GitHub API rate limits, configure a Personal Access Token:

1. **Create a Fine-grained GitHub PAT (Recommended):**
   - Go to https://github.com/settings/tokens?type=beta
   - Click "Generate new token"
   - Configure the token:
     - **Token name:** "dotnet-ci-dashboard" (or your preference)
     - **Expiration:** 90 days (or your preference)
     - **Repository access:** Select "Only select repositories"
       - Choose: `canonical/dotnet-ci`
     - **Repository permissions:**
       - **Actions:** Read-only ✅ (this is all you need)
   - Click "Generate token" and copy it (starts with `github_pat_`)

2. **Configure the token:**
   - Open `appsettings.Development.json` (for development)
   - Or use environment variable: `GitHub__Token`
   - Or use user secrets: `dotnet user-secrets set "GitHub:Token" "your_token_here"`

3. **Example appsettings.Development.json:**
```json
{
  "GitHub": {
    "Token": "github_pat_yourTokenHere"
  }
}
```

**Security Note:** Never commit tokens to source control. Use `appsettings.Development.json` (gitignored), environment variables, or user secrets.

## Running the Dashboard

```bash
cd src/Canonical.DotNet.Ci.Dashboard
dotnet run
```

Then open http://localhost:5000

- **Home:** Landing page with links to available CI dashboards
- **Daily VMR Build:** http://localhost:5000/vmr-daily - Matrix view of .NET VMR builds

## Project Structure

- `Models/` - Data models for GitHub API responses and dashboard data
- `Services/GitHubActionsService.cs` - GitHub Actions API client
- `Components/Pages/Home.razor` - Landing page with CI dashboard links
- `Components/Pages/DailyVmrBuild.razor` - VMR daily build dashboard
- `Components/Layout/NavMenu.razor` - Navigation sidebar
- `wwwroot/css/dashboard.css` - Dashboard styling with Ubuntu color palette

## Development

Built with:
- .NET 10.0
- Blazor Server
- GitHub Actions REST API

