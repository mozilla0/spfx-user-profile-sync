import * as React from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { Version } from '@microsoft/sp-core-library';
import { type IPropertyPaneConfiguration, PropertyPaneTextField, PropertyPaneLabel } from '@microsoft/sp-property-pane';
import { BaseClientSideWebPart } from '@microsoft/sp-webpart-base';
import { IReadonlyTheme } from '@microsoft/sp-component-base';

import * as strings from 'UpsSyncAdminWebPartStrings';
import { UpsSyncAdmin, IUpsSyncAdminProps } from './components/UpsSyncAdmin';
import { SharePointService } from './services/SharePointService';
import { IServiceConnection } from './models';

export interface IUpsSyncAdminWebPartProps {
  /** Optional: Dienst-URL; leer = Mandanteneigenschaft «UpsSync.Config» verwenden. */
  apiUrl?: string;
  /** Optional: App-ID-URI der API. */
  appIdUri?: string;
  /** Optional: öffentlich erreichbare URL einer ARM-Vorlage für «Im Azure-Portal bereitstellen». */
  templateUrl?: string;
}

export default class UpsSyncAdminWebPart extends BaseClientSideWebPart<IUpsSyncAdminWebPartProps> {
  private _root: Root | undefined;
  private _hostLabel: string = 'SharePoint';

  protected async onInit(): Promise<void> {
    await super.onInit();
    if (this.context.sdks.microsoftTeams) {
      try {
        const ctx = await this.context.sdks.microsoftTeams.teamsJs.app.getContext();
        this._hostLabel = ctx.app.host.name === 'Outlook' ? 'Outlook' : ctx.app.host.name === 'Office' ? 'Microsoft 365' : 'Teams';
      } catch {
        this._hostLabel = 'Teams';
      }
    }
  }

  public render(): void {
    const pc = this.context.pageContext;
    const tenantUrl = `${new URL(pc.web.absoluteUrl).origin}`;
    const local: IServiceConnection | undefined = this.properties.apiUrl && this.properties.appIdUri
      ? { apiUrl: this.properties.apiUrl, appIdUri: this.properties.appIdUri }
      : undefined;

    const element = React.createElement<IUpsSyncAdminProps>(UpsSyncAdmin, {
      sp: new SharePointService(this.context.spHttpClient, pc.web.absoluteUrl, tenantUrl),
      aadFactory: this.context.aadHttpClientFactory,
      tenantId: pc.aadInfo?.tenantId?.toString() ?? '',
      userUpn: pc.user.loginName || pc.user.email,
      hostLabel: this._hostLabel,
      localConnection: local,
      templateUrl: this.properties.templateUrl,
      onSaveLocalConnection: c => {
        this.properties.apiUrl = c.apiUrl;
        this.properties.appIdUri = c.appIdUri;
      }
    });

    if (!this._root) this._root = createRoot(this.domElement);
    this._root.render(element);
  }

  protected onThemeChanged(currentTheme: IReadonlyTheme | undefined): void {
    if (currentTheme?.semanticColors) {
      this.domElement.style.setProperty('--bodyText', currentTheme.semanticColors.bodyText || null);
    }
  }

  protected onDispose(): void {
    this._root?.unmount();
    this._root = undefined;
  }

  protected get dataVersion(): Version {
    return Version.parse('1.0');
  }

  protected getPropertyPaneConfiguration(): IPropertyPaneConfiguration {
    return {
      pages: [{
        header: { description: strings.PropertyPaneDescription },
        groups: [{
          groupName: strings.ConnectionGroupName,
          groupFields: [
            PropertyPaneLabel('info', { text: strings.ConnectionInfo }),
            PropertyPaneTextField('apiUrl', { label: strings.ApiUrlLabel, placeholder: 'https://func-…azurewebsites.net/api' }),
            PropertyPaneTextField('appIdUri', { label: strings.AppIdUriLabel, placeholder: 'api://…' }),
            PropertyPaneTextField('templateUrl', { label: strings.TemplateUrlLabel, description: strings.TemplateUrlDescription })
          ]
        }]
      }]
    };
  }
}
