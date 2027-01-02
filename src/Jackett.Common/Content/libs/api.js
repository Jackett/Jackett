var api = {
	version: "2.0",
	root: "/api",
    key: "",

	getApiPath: function(category, action) {
	    var path = this.root + "/v" + this.version + "/" + category;
	    if (action !== undefined)
	        path = path + "/" + action
	    return path;
	},

	getAllIndexers: function(callback) {
	    return $.get(this.getApiPath("indexers"), callback);
	},

	getServerConfig: function(callback) {
	    return $.get(this.getApiPath("server", "config"), callback);
	},

	getIndexerConfig: function(indexerId, callback) {
	    return $.get(this.getApiPath("indexers", indexerId + "/config"), callback);
	},

	updateIndexerConfig: function(indexerId, config, callback) {
	    return $.ajax({
	        url: this.getApiPath("indexers", indexerId + "/config"),
	        type: 'POST',
	        data: JSON.stringify(config),
	        dataType: 'json',
	        contentType: 'application/json',
	        cache: false,
	        success: callback
	    });
	},

	deleteIndexer: function(indexerId, callback) {
	    return $.ajax({
	        url: this.getApiPath("indexers", indexerId),
	        type: 'DELETE',
	        cache: false,
	        success: callback
	    });
	},

	testIndexer: function(indexerId, callback) {
	    return $.post(this.getApiPath("indexers", indexerId + "/test"), callback);
	},

	resultsForIndexer: function(indexerId, query, callback) {
	    return $.get(this.getApiPath("indexers", indexerId + "/results?apikey=" + this.key), query, callback);
	},

	getServerCache: function(callback) {
	    return $.get(this.getApiPath("indexers", "cache"), callback);
	},

	getServerLogs: function(callback) {
	    return $.get(this.getApiPath("server", "logs"), callback);
	},

	updateServerConfig: function(serverConfig, callback) {
	    return $.ajax({
	        url: this.getApiPath("server", "config"),
	        type: 'POST',
	        data: JSON.stringify(serverConfig),
	        dataType: 'json',
	        contentType: 'application/json',
	        cache: false,
	        success: callback
	    });
	},

	updateServer: function(callback) {
	    return $.post(this.getApiPath("server", "update"), callback);
	},

	updateAdminPassword: function(password, callback) {
	    return $.ajax({
	        url: this.getApiPath("server", "adminpassword"),
	        type: 'POST',
	        data: JSON.stringify(password),
	        dataType: 'json',
	        contentType: 'application/json',
	        cache: false,
	        success: callback
	    });
	},

	getApps: function(callback) {
	    return $.get(this.getApiPath("apps"), callback);
	},

	// some of the responses have no content, so the data type is not set
	sendAppRequest: function(method, action, data, callback) {
	    return $.ajax({
	        url: this.getApiPath("apps", action),
	        type: method,
	        data: data === null ? undefined : JSON.stringify(data),
	        contentType: 'application/json',
	        cache: false,
	        success: callback
	    });
	},

	getAppCategories: function(callback) {
	    return this.sendAppRequest('GET', "categories", null, callback);
	},

	addApp: function(app, callback) {
	    return this.sendAppRequest('POST', undefined, app, callback);
	},

	updateApp: function(appId, app, callback) {
	    return this.sendAppRequest('PUT', appId, app, callback);
	},

	deleteApp: function(appId, removeIndexers, callback) {
	    return this.sendAppRequest('DELETE', appId + (removeIndexers ? "?removeIndexers=true" : ""), null, callback);
	},

	testApp: function(appId, app, callback) {
	    return this.sendAppRequest('POST', "test" + (appId ? "?id=" + encodeURIComponent(appId) : ""), app, callback);
	},

	previewApp: function(appId, callback) {
	    return this.sendAppRequest('POST', appId + "/preview", null, callback);
	},

	previewAppUpdate: function(appId, app) {
	    return this.sendAppRequest('POST', appId + "/preview-update", app);
	},

	syncApp: function(appId, callback) {
	    return this.sendAppRequest('POST', appId + "/sync", null, callback);
	},

	syncAllApps: function(callback) {
	    return this.sendAppRequest('POST', "sync", null, callback);
	}
}
